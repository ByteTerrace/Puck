# Puck.World.Server

Puck.World.Server runs authoritative world simulation: the entity table, the tick
step, the capability-grant authority model, the QUIC peer transport,
the addon host seam, player profiles and their storage, and the deterministic
replay codec. It consumes
the document and protocol shapes from
[`Puck.World.Schema`](../Puck.World.Schema/README.md) and
[`Puck.World.Protocol`](../Puck.World.Protocol/README.md) and knows nothing about
rendering or input devices—the same architecture lane profile that fences
those two projects (see `build/Architecture.props`) denies this project every
presentation and backend assembly. The composition root that hosts it is
[`Puck.World`](../Puck.World/README.md).

Project references: `Puck.World.Schema`, `Puck.World.Protocol`, `Puck.Networking`,
`Puck.Storage`, `Puck.Hosting`, `Puck.Assets` (the release and authority content pins),
`Puck.Abstractions`, `Puck.Attestation`, `Puck.Audio`, `Puck.Physics`,
`Puck.Shaders`, `Puck.SignedDistance`, `Puck.State.Rules`, `Puck.State.Search`, and—through the schema—`Puck.State`, whose
reader, catalog, topologies, and rule evaluator the tick runs; `WorldRuleHost`
is the evaluator's host (`WorldRuleHost*.cs`: the reads, the mutation door, the
world's effect arms—over the arena, `WorldServer.Arena.cs`, see below—plus the
queries, patterns, decisions, trace, diagnostics, flock affinities, identity
facts and influence facts), reached from the server as
`WorldServer.RuleHost`, and
interactions and decisions stay here as
the rule kinds only a world evaluates. The addon guest runtime itself is
[`Puck.World.Addons`](../Puck.World.Addons/README.md), which references this
project rather than the reverse—see `IWorldAddonHost` below.

Cloud credentials and host metadata are extension concerns. Server consumes the
provider-neutral storage, neighbour, publication, and retirement contracts.
`Puck.World.Azure` owns the Azure implementations; composition roots explicitly
install them. The existing architecture gate rejects direct Azure SDK API use
from Schema, Protocol, Server, and Client.

Recorded providers and durable external operations share the engine's authority
and replay paths. Operators start with [declarative composition](ExtensionConfiguration.md).
Developers can use [Hosting service extensions](ExtensionHosting.md)
for scoped clients and the shared worker. See [Extensions and external operations](Extensions.md) for
the hosting contract, operation recovery, and the distinction between a
deterministic WASM guest and a provider whose contributions are recorded.
The optional [Azure resource extension](../Puck.World.Azure/README.md) supplies
an ARM provider without adding Azure management dependencies to the server.

## The tick (`WorldServer.cs`)

`WorldServer.Step` advances one exact fixed tick, in a pinned order its own
XML documentation states: admit queued recorded-extension contributions,
then tick the mounted addon guests
(`IWorldAddonHost.TickAddons`—decodes and validates, applies nothing) →
drain the buffered live edits (mutations and whole-document swaps) → drain the
buffered intents → apply the guests' contributions
(`IWorldAddonHost.ApplyContributions`) → fold each human-occupied body's
contributions (`FoldChannelContributions`) → settle per-body contention →
advance every body → resolve the guests' reads
(`IWorldAddonHost.ResolveReads`) → deliver the tick's `WorldSnapshot`.

A quiet tick's cost splits across two shapes: the animating population's own
contact solves against the compiled solid field
(`WorldSolidField`/`FixedFieldContactSolver`, walked once per awake body's
`Advance`), and every rule operand's row-version/value read through
`WorldDefinition.StateCatalog`. `WorldStateSection` owns an immutable copy of
every list it carries (`World`/`Body`/`Identity`/`Lattices`), taken at
construction and again on every `with`, so a candidate that changes shape is
always a new `StateRaw` reference—the batch compose path
(`WorldDocument.Compose.Batch.cs`) commits each cell write through
`WithWorldState` rather than editing a shared row list in place, and
`WorldStateCatalogLawTests` pins that an in-place edit of a caller's own array
can never reach an already-built section. `WorldDefinition.StateCatalog`
therefore keys its compiled product to the `StateRaw` reference
(`ConditionalWeakTable`) and trusts a warm hit without re-walking the section's
shape—the walk runs once, at the reference's first read, never again for
that reference. The contact-solve share is real per-body physics work against
a program sized by every district's solid geometry, but each field query walks
only the instances and chains of shapes near it, skipping the rest by sphere
bounds that move no answer
([queries and determinism](../../docs/rendering/sdf/queries-and-determinism.md)).
`puck bench world`'s "world: idle tick (median)" row with its per-tick
contact work counts, and `experimental/tests/Puck.World.Games.Tests/HandleTickPathLawTests.cs`,
are the read-backs.

Every non-intent submission arrives as one `SubmissionEnvelope` through
`WorldServer.Submit`—a single ordered domain, drained in submission order.
Enqueue and drain both run under the same authority gate `Step` and every
federation operation hold (`WorldTick.EnqueueOrdered` is the one door), so the
queue and its reentrancy guard are single-threaded state. A drain reached
without that gate can be skipped by another thread's in-flight drain, which
would leave an already-applied population change—an admitted arrival—standing
without the grant rows its own queued event carries.
The same queue also carries the server-authored `PeerAdmitted` and
`PeerDisconnected` entries; clients cannot submit those events. They apply
through the population/grant doors and are exposed to the replay tape only
after their point of effect, and only when they are authority inputs (a peer
connection opened or closed): an event a recorded cause produces, such as an
install reconciling inhabitants, is re-derived by re-executing that cause.
On the in-process loopback that drain runs inline on the tick thread before
the `Submit*` call returns, so commands, grants, session requests, and queries
apply synchronously at submit, while definition swaps and mutations buffer to
the tick boundary. The practical consequence for scripts: within one stdin
batch, a grant submitted before a command is visible to that command, and a
mutation followed by an `Immediate` read is serialized by the console's drain
barrier (see the console section of
[`Puck.World`'s README](../Puck.World/README.md)). Results return through
typed completions (`WorldSubmissionResult`); its `Mutation` case carries a
`WorldMutationOutcome`—the applied/refused decision bound to the exact actor
and payload, independent of a `WorldMutationPersistenceStatus`
(`NotRequested`/`Pending`/`Durable`/`RecoveryRequired`) and, once durable, a
`WorldDurableWatermark` naming the covering root publication, checkpoint, and
journal sequence. Every outcome also carries the `WorldDocumentVersion` of
the live document it was decided against: the install an applied mutation
produced, or the document a refusal met. `WorldServer.DocumentVersion` is that
version: an activation minted per server and the install ordinal
`WorldDocument.AdoptDefinition` moves forward at every install. Deliveries
fan out through
`WorldOutputHub.cs`, which supports multiple subscribed sinks. A sink's live
definition delivery is `DeliverDefinition` after a shape change or
`DeliverState` after a value-only write—see `Puck.World.Protocol`'s
`IClientSink`. Both leave through `WorldDocument.DeliverPending`
(`WorldDocument.Delivery.cs`); a state delivery's `WorldStateStamp` names the row
ordinals `WorldServer.MarkPublished` saw move since the last delivery
(`WorldServer.StateStamp.cs`), or everything after the arena was rebuilt.

## Hosted release records

`WorldReleaseManifest` gives a composed package one immutable identity over its
engine image digest, stable world definition pins, artifact hashes, and the
declared persistence and peer contracts. `WorldReleaseGroupStore` persists the
single deployment-group root in the private object store with create-only and
if-match writes, so a coordinator can resume the same operation and a stale
writer cannot advance it. Its validation enforces the sequential prepare, drain,
activation, verification, and commit boundary; only a durable committed record
may open admission. A post-commit failure follows the committed release. The
transition policy requires a metadata-aware coordinator for changed definitions;
the packaged runner must qualify their actual preservation rule in both directions.
Managed silo admission consumes the
group root and fences its explicit publication barrier. The CLI's Azure adapter
uses this coordinator for deployment, rollback, and explicit group restore.
The restore implementation is undergoing local acceptance; cloud acceptance is
still outstanding.

Each durable operation advances through one required action per phase, with
its own recovery behavior on failure:

| Phase | Required action and recovery behavior |
|---|---|
| Prepare | Verify artifacts, pair qualification, retention, free capacity, and current state on an isolated copy with external effects disabled. Failure leaves the serving release untouched. |
| Drain | Close new admission and transfer initiation across the group, settle outstanding cross-boundary obligations, freeze at a pump boundary, and await final persistence. Record the coherent recovery roots. |
| Activate | Stop the old writer, acquire fresh fences, recheck the final frozen state, apply the admitted transition to a candidate recovery branch in storage, and boot the target privately. Preserve the recorded recovery roots. |
| Verify | Exercise recovery and continuation using the target image, persist its initial authoritative state, and check health and bindings. Verification writes must not manufacture player progress or external effects in the production state. |
| Commit | Publish the active release and its coherent state references durably, then open admission. An interrupted admission-open step resumes the committed release. |

Every release manifest carries `coordinatorContract: puck.world.release.restore.v1`
in its canonical identity. It is the one supported contract: metadata
publication, receipt-aware packaged qualification, and closed-group rewind.
Validation refuses a manifest without the member, or with any other value, by
name. Manifest and archive pins parse through `Puck.Assets.ContentPin`, which
admits only lowercase `sha256/<hex64>`. `WorldReleaseCoordinatorContractLawTests`
and `WorldReleasePinLawTests` hold these rules.

`WorldReleaseRestore` inspects a complete retained point before starting an
explicitly acknowledged rewind. `WorldReleaseRewindBoundary` pins the enforced
policy and group inventory in each authority root. Hosting cannot reopen those
roots without the same closed group. A recovery point keeps its capture time,
full checkpoints, and receipt provenance; a qualification export has no
rewind proof. A closed group's point is a baseline
(`WorldReleaseRewindBoundary.Baseline`): each checkpoint names the group's
authorities, and restoring it ends every traveler minted outside them inside
the restore function (`WorldPersistence.EndRewoundGuests`), so a player who
was present at the capture is not in the restored world.
`WorldReleaseRewindBoundary.RequireContained` proves what the baseline keeps:
settled departures, no open reservation from a world of the group, and no
forwarding route that leaves it. Restore first protects current state, then publishes the selected
checkpoints privately. Current operation receipts, journal numbering, and fresh
writer generations survive the rewind. Pre-commit failure follows the ordinary
protected-source recovery path; post-commit resume never reapplies the point.
Disposal of local forwarding arms after retirement releases process resources
without changing the frozen destination or throwing a stale-authority error.

`WorldReleaseMetadataTransition` supplies the first isolated preservation rule:
merge only the published author-metadata delta into the checkpoint's live definition
and undo base. It proves both package definitions through a drawn copy
(`WorldDefinitionLoader.TryProvePublishable`, the proof a release read runs), validates both
resulting documents, retains unrelated live edits,
and refuses a conflict at its metadata path. Object members merge independently;
arrays are whole values. Reintroducing a removed custom key may change JSON member
order, while its value survives. Every other checkpoint section and every other
definition section stays unchanged. `WorldReleaseMetadataTransitionLawTests`
exercises continuation, reverse application, and undo after rollback.
`WorldAuthorityBlobStore.PrepareReleaseMetadataAsync` binds that rule to the exact
package pair and protected drain root during `Activate`. It publishes the target
definition, transformed checkpoint, and operation receipt in one root CAS, advances
the unowned epoch, and retains existing receipt references. A matching receipt
makes retries read-only even after candidate activation and subsequent saves.
`WorldReleaseMetadataPublicationLawTests` covers interrupted uploads, lost root
responses, a competing authority, phase changes, and current-state conflicts.
The Azure activation adapter calls this publisher for changed definitions.
Before live drain, the CLI uses the same publisher on disposable forward and
reverse fixtures and compares complete imports in both packaged images. Only
metadata changes can pass; unsupported definition sections and conflicting live
values refuse. A deployment never reaches that refusal for a definition changed
outside metadata: `WorldReleaseCoordinator.FindDefinitionResetAsync`, using the
transition's own comparison (`WorldReleaseMetadataTransition.ChangesOutsideMetadata`),
sends it down the reset path while hosted data is scratch. Qualification is repeated for rollback against the latest state.
Published package definitions are parsed as composed documents, so a boot draw
may still be unfilled. The checkpoint's live definition and undo base use the
strict saved-state reader. Both packages are parsed through
`WorldDefinitionLoader.TryParseBeside` with the store's document directory, the
directory its checkpoints decode beside, and the transition resolves both packages
and both checkpoint documents beside that one directory, so a world whose assets
are relative paths (the debug world's voices and tunes) qualifies as its silo
runs it. `LoadPublishedDefinitionBytesAsync` reads exact
root-selected source bytes for bootstrap retry checks without initializing draws;
`LoadDefinitionAsync` remains the runtime-loading path.

`WorldAuthorityReceiptSnapshot` retains the exact receipt chain and index selected
by a captured authority root. Validation checks their pins, budgets, unique
operation IDs and complete agreement; it does not regenerate receipt bytes.
`CaptureReceiptSnapshotAsync` reads only that root's immutable graph, so later
publications cannot enter the capture. The caller must select the root in its
checkpoint publication queue. `CreateReleaseFixtureAsync` can create a disposable
authority with that history and a complete checkpoint, preserving sequence and
journal coverage while assigning an unowned epoch. Existing authority refuses.
Directory laws verify original lookups, duplicate-operation decisions after
continued gameplay, partial uploads and competing publication. Automatic export
selects these roots in the silo's publication queues, and the CLI uses this fixture
constructor. Each packaged qualification leg reads every captured receipt after
import and continuation, then checks duplicate and conflicting retries against its
drained disposable authority. The outer runner independently checks its inventory
hash; exercise reports without this proof refuse.

`FreezeForRetirement` is a permanent, host-owned activation boundary. Under the
authority gate it drains accepted edits without stepping simulation, then closes
admission. `Step`, `Advance`, and the administrative drain cannot advance a retired
activation; external authority closures refuse by name. Its checkpoint remains
capturable so a failed final save can retry the same frozen state. A fresh server
must be activated to resume. This is distinct from a player-visible pause.

`WorldReleaseGroupStore` is the hosting root for a managed deployment group. It
guards active and previous release identities, one pending operation, retained
recovery roots and history, rollback eligibility, and group admission with one
private-store CAS. Commit records a fresh group activation claim; the silo
separately verifies every current per-world fence before its explicit all-row
publication. Pre-commit recovery clears the failed candidate without marking
it active, while finalization retains recovery references and closes only the
rollback window. A committed and admitted operation remains retained but is no
longer unfinished: it permits fresh qualification export and rollback preflight.
`HasUnfinishedOperation` exposes that distinction without changing the stored wire
format. Pending and retained operation identifiers cannot be reused for a new
operation because their immutable recovery roots already belong to earlier work.
The CLI exposes guarded finalization for the configured Azure group.
The group root is the live hosting
record; the CLI status verb reads the configured Azure group or validates a
supplied local copy and explains its next action. `WorldReleaseCoordinator` is the shared guarded transition
driver: it requires a qualification runner receipt, records each durable phase
before invoking a runtime effect, and persists pre-commit recovery before
restoring a source. The Azure command adapter supplies its worker lifecycle driver;
cloud failure acceptance remains separate from the local coordinator laws.
The CLI's `resume` command selects a pending operation and loads its retained deployment
inputs; it refuses missing packages, secret versions, or compute templates.

`WorldReleaseArchive` retains canonical manifests and exact package files in the
same private object store. File objects use full SHA-256 pins; the manifest is
published last, so an interrupted upload cannot expose a partial release.
Retries reuse matching objects and refuse corrupt retained bytes. A new
coordinator can recover the package without the original runner's directory.
The Azure drain adapter can also rediscover an operation's already protected
roots after its worker stops. This lookup validates retained payloads and never
captures newer state; an incomplete inventory still requires a successful drain.
`WorldReleaseFixtureArchive` retains coherent qualification captures supplied by
the silo's shared pump boundary. Each request publishes its inventory after all
checkpoint and receipt objects pass hash and readback checks. The inventory preserves the
source release, machine identity, complete world set, row ticks and receipt snapshot
pins. Receipt envelopes use `puck.world.receipts.v1`, preserve their original index
and chain bytes, and reject unsupported or noncanonical input. It does not
sample mutable authority roots or carry production signing keys. The CLI builds
a disposable store from those exact checkpoints and receipt graphs; incomplete and corrupt captures
refuse before qualification, and an inventory row without its receipt snapshot pin
is malformed. Empty worlds with no compiled body kits preserve
their empty population and zero selection sentinel; they cannot restore actual
bodies or another kit index without a kit.
Registry image retention and packaged qualification remain separate preflight
requirements; archiving a manifest does not establish either of them.
The CLI's Docker runner compares complete imports of one offline fixture in both
packages, then repeats the comparison over candidate-written continuation state.
Receipts carry full evidence hashes and matching forward and reverse import
hashes; the coordinator refuses mismatches. The receipt covers the states actually
exercised, not every state a changed game might reach. Checkpoints preserve named
handheld machine cores, held input, exact pacing, instance generations, and each
named binding's on-change memo after draining accepted work. Restore requires the same firmware, cartridge, and core
format identity. Pumped addon guests, applied screen operations, live coupled
machine links, and enabled machine rewind history still refuse capture by name.
Worlds exercising those unsupported states cannot pass qualification yet.

The coordinator's real-host tests cover two-row deployment, subsequent gameplay,
rollback using that latest state, and interrupted source recovery under fresh
fences. These tests use one compiled engine and do not establish compatibility
between independently packaged binaries. Bootstrap commits have no predecessor
and advertise no rollback target. Finalization also works after a failed rollback
returns to the source, retaining its history and recovery points.

## Rule effects land on the arena (`WorldRuleHost.cs`, `WorldServer.Arena.cs`, `WorldRuleHost.Arms.cs`)

`WorldServer` is the rule evaluator's host: it implements `IStateReader`,
`IEffectHost`, `IArenaTransformHost`, `IRuleOwner` and `IRuleRefusalSink`, and
every state read and write of a tick addresses one `StateArena` (`Puck.State`).
The arena is the authoritative state during a tick, and a value written there
reaches everything outside it through one boundary, `WorldServer.PublishArena`,
at the end of the tick's rule evaluation. A reader outside the rule loop sees
the state as of the previous publication.

A publication reads the journal's changed-row flags, marks state delivery
pending, and reconciles the consumers that keep their own copies of a value.
These include drive gates, field inputs, body scales and cell-driven inhabit
counts. A rule firing publishes its committed state writes before its prepared
document edit reconciles those consumers.

One rule firing is one arena journal scope. What a firing promises depends on
the kind of effect:

| Kind | Examples | Promise |
|---|---|---|
| Arena write | `setState`, a transform, a transfer | Inside the scope: lands with the commit or rewinds with it. |
| Transactional arm (`EffectNeeds.Transactional`) | a placement or HUD panel upsert or removal | Inside the promise. The firing's rows compose in order into one `WorldMutation.Batch`; the transaction composes each row against what the preceding rows leave. The batch is prepared once (`IEffectHost.PrepareTransactional`): every gate of the mutation door that can refuse it runs while the firing can still rewind. The commit installs the prepared batch, which cannot refuse. |
| Delivered arm (`EffectNeeds.Irreversible` alone) | a cue, a pose, a body motion, a rigid impulse, a field paint, a save | Outside the promise. It is preflighted before the commit, against what the earlier arms of the firing would leave where the host models that (a rigid impulse lands on the velocity the earlier impulses leave), and fired after the commit in authored order. A delivery that refuses is one counted refusal (`IrreversibleArmFailed`); it undoes nothing and stops no later delivery. |

A preflight installs nothing: the scope is still open, so the document it
judges against is a proposal and the installed document never carries a write
that may rewind.

The mutation door is two steps for the same reason.
`WorldDocument.TryPrepareMutation` checks admission before choosing the execution
path. State commands stage their writes in an arena journal scope. Document
edits stage their candidate, compiled rules, solids, replacement arena and host
plans. Successful preparation mints a `WorldPreparedMutation`. Its install
consumes the result once. Disposal rewinds pending state writes or releases
pending host plans. A rule firing prepares before its own scope commits and
installs after.
Value-only installs reuse the arena and preflight their import against its
live key and visibility budgets, including names retained after cell removal.

A submitted operation takes the same kernels. `WorldArenaTransforms.TryApply`
resolves one authored `StateTransform` to ordinals and interned keys through the
rule compiler, applies it inside a journal scope on an arena loaded from the
definition it composes against, reads the candidate back, and rewinds, so the
composition is pure and the ordinary mutation pipeline installs the result. The
one authority an operation carries is decided there, at the ingress that stamped
the acting principal: an `observe` submitted by anyone but the world's own rules
is refused by name, and a phase guard admits against the arena's own
phase-sequence column before advancing it.

A re-declared row set (`WorldMutation.UpsertStateRow`, `RemoveStateRow`, an
addon-installed row) prepares its replacement arena before the mutation
commits. The replacement is born with the rows the mutation named and loads
every other row's live values (see [what an install rebuilds](#what-an-install-rebuilds));
it carries the runtime key ledger plus the participant and identity lanes; a
capacity refusal therefore leaves both the installed document and arena alone.
A whole-document rebuild (`world.load`, `world.reload`, `world.reset`, and the
load door a history seek restores through) prepares its replacement the same
way, before anything moves and after every refusal that judges the candidate
alone (a population capacity other than the boot-allocated one refuses by name
there, before any arena is built), whenever the candidate's state catalog is not the
live arena's (`WorldServer.ReloadsArenaInPlace`): the candidate's rows are the
truth it installs, so a row it re-declares with another kind, shape or trait
installs as declared, and a section no arena holds refuses the rebuild by name
(`RowReshapeJumpLawTests`). `SyncArena`, which the doors that cannot refuse
(an undo, a checkpoint's rule recompile) reach, installs the same replacement;
it reloads the live columns in place only for the catalog they already hold.

A value write (a cell write or removal, or a whole-row write that moves cell
values alone) costs the row it touches. Its compose seeds a scratch arena with
that row alone (`StateArena.TryLoadSeeding`, which also seeds a derived
board's tokens and codes rows) and exports only the rows the compose scope
wrote, so every other row of the candidate is the installed document's own
instance. The install then loads only the rows that are not those instances
(`WorldServer.SyncArenaValues`): an unwritten row keeps its columns, its
version and its generation, and the state delivery names the written row alone
as moved. `puck bench world` counts the arena versions and installed rows one
such write moves. The compose store is borrowed from a cache scoped to the
catalog, with declaration and lane-width checks before reuse. Its seeding
load runs inside the compose scope: rewind releases the cells and speculative
keys after both success and refusal. Concurrent or recursive composition
borrows a separate store; the cache retains only one returned store.

State batches and same-declaration row writes apply directly against the live
arena (`WorldDocument.StateCommands.cs`). Every member passes the original
authority and cell admission doors inside an atomic arena transaction, and
every committed command keeps its journal entry, narration, echo and
completion.

Every state transaction (a rule firing, an addon batch, a console state
command) validates and commits in proportion to what it wrote
(`WorldServer.StateTransactions.cs`). The arena's journal names the written
rows (`StateArena.FlagOpenRows` with a written list); validation checks the
edit grant of those rows only, the token-domain relations whose member or
domain row was written, and input selection only for the owners routing a body
whose selection registers (a body-state selector's counter, or the kit
assignment's selectors' registers) the transaction touched
(`WorldInputRuntime.TouchedSelectionBodies`, over
`StateArena.CollectOpenLaneOrdinals`) or whose drive-gate cells it wrote
(`StateArena.TryCollectOpenKeys`). The commit resynchronizes those owners
alone, and resyncs the drive gate of each written key alone
(`WorldGrants.SyncDriveGate`); only a change to a drive-gate row that no key
describes resyncs the gate index and every owner. A
firing that writes nothing input selection reads costs the input runtime
nothing. Keep it proportional: three selection passes over every owner per
firing measured 18 % of the headless debug World's tick in a thread-time
trace, at about 94 firings a tick. The rule-work sheet prices what a commit spends beyond the effects:
`WorldBodyStateEffect.Cost` adds one owner's revalidation for a selection
register and the written body's own resync (`WorldPopulation.SyncBodyCells`)
for a scale, kit or look register, and `WorldRuleWorkBudget` adds one body's gate
and owner resync to a line that writes a drive-gate row.

### The action-state slot lanes (`WorldActionStateLane.cs`)

Every body's named action state — the `state.body` and `state.identity`
declarations `FixedWorldKit.CompileActionStateFile` compiles into one world-wide
register file — is stored in the arena's slot lanes and nowhere else.
`WorldActionStateLane` resolves each register slot to its catalog row once per
installed catalog (`WorldServer.AdoptLayout`), and each `WorldBody` holds only
that binding plus its own entity index, which is the lane ordinal on both lanes.

The roster is the entity table, by construction rather than by convention at
each caller: `WorldPopulation.Entry.Active` is the only thing that joins an
ordinal — birthing every register at its authored initial — and the only thing
that releases one. A slot that stops being occupied therefore clears what it
answered and the next occupant is born rather than inheriting it, and a call
site that marked a slot occupied without minting a body would still get a
joined ordinal instead of one that silently reads zero. `BindActionStateLane`
hands a body its address only; a restore marks the slot occupied before writing
the registers it captured. A binding reconciles the roster against the live
table, so a fresh arena re-joins every active ordinal.

Replacing the arena does not lose what the lanes hold. Every replacement, a
prepared mutation's, a rebuild's or `SyncArena`'s, copies them before it is
adopted, so replacement cannot silently re-birth every live body's registers.

The values therefore fold into the `Arena` hash component with the rest of the
store; `BodyActionState` folds the declaration and the per-lane trigger runtime
(press latches, fact-held edges, recency clocks) only. A checkpoint carries the
lane image through `WorldBodyTransferState.ActionState`, captured by
`CaptureActionState` and written back by `RestoreActionState`; a federation
arrival loads its carried registers into the lane through
`ApplyTransferActionContinuity`, settling each through the destination's own
envelope — a range clamps to its nearest admitted value, a closed set has none
to clamp to and settles the register to its authored initial, narrated by name
on `body.arrival`. A register the arrival does not name keeps what this
authority's own birth put there. A world rule writes a `state.body` Counter
with `setBodyState` (`WorldBodyStateEffect`, `WorldRuleHost.FireBodyState`),
settled through the body's envelope like a kit action's write and rewound with
the firing's journal scope. A kit recompile (`WorldBody.RecompileKit`) leaves
the lanes alone and keeps the read-back of every slot declared again under the
same name, kind and lifetime. `BodyActionStateLaneLawTests` pins the lanes and
`RowSelectorLawTests` the rule write, the recompile and the crossing.

A cell write or removal composes through an arena, not through the row list:
the write's row record decides its kind and its cycle from the candidate built
so far, and the store, the envelope, the capacity, the eviction and the settled
clock are the arena's, so a submitted write and a rule's own write are admitted
by one rule. A lone write loads an arena, applies, exports and rewinds
(`WorldDocument.Compose.cs`'s state-cell arms); `WorldMutation.Batch`
composes as one edit over ONE arena for all of its cell members
(`WorldDocument.Compose.Batch.cs`). A member of any other kind composes
through its own arm, and one that rewrites the state section drops the arena so
the next cell member loads a fresh one over what that member produced. The
running candidate is re-seated over the arena's export only where something
other than a cell write needs it—before a non-cell member composes, before a
document-value refresh actually reads it back, and once more when the batch
finishes—never once per write: `WorldStateSection` owns an immutable copy of
its own row list, so the export is the one point that copy is paid for, and a
run of independent cell writes pays it once for the whole call. The
document-value
refresh runs against one referenced-row set per batch
(`WorldStateDocumentValues.CollectReferencedRows`), collected on the first
state member and reused until a member that can add or drop a reference (a
whole-row write, an edit to another section) drops it; a member whose row is
in the set refreshes the values bound to that row (`WorldStateDocumentValues.TryRefresh`)
exactly where a one-by-one compose would. A batch installs the same document its members
reach one by one, a member that reads a row an earlier member wrote included
(`tests/Puck.World.Server.Tests/BatchComposeLawTests.cs`), and one refused member
refuses the whole batch.

The refresh has a mirror for the other direction: a mutation that itself
carries a `state.` reference (a creation whose shapes bind a cell, a placement
whose position names one) resolves its candidate's values after composing
(`WorldDocument.TryCompose`, `WorldStateDocumentValues.HasReference` over the
mutation), so validation and the derived rebuilds read a resolved holder. The
`UpsertCreation` arm additionally resolves the submitted row against the current
state before canonicalizing it (`TryResolveSubmittedRow`), because the
canonicalizer reads bound values ahead of that resolution; a reference naming no
declared cell refuses there by name. Both copy only the paths to the values they
resolve (`WorldStateDocumentValues`). `tests/Puck.World.Server.Tests/WorldRowFieldEditLawTests.cs` owns the laws.

### What an install rebuilds

A mutation changes only the state rows it names. It composes over the installed
document carrying the arena's values (`MaterializeArena`), and every row it did
not write is the very instance that export holds. Before the install is
classified, `WorldDocument.NameStateEdit` returns each such row to the installed
document's own declaration, so the candidate's state section differs from the
installed one in the named rows alone, and a mutation that named none holds the
installed section itself. The installed document's rows are declarations and
seeds; the arena holds the live values. An unnamed row therefore keeps the
per-cell traits of cells a rule removed, which an export of the arena cannot
carry. A section that declares pools, or a mutation that changes a part of the
section other than its rows (spaces, enums, records, lanes), is the candidate's
whole and seeds every row.

`WorldDocument.InstallKindOf` classifies every prepared mutation once, against the
document it was composed over, and the prepare step, the install and the
population forecast all read that answer:

- **Value**: a state-value mutation that keeps the state catalog and rebinds no
  population look loads the rows it named into the live arena and keeps every
  compiled product. A plain cell or value-only row write never gets here: it is a
  state transaction on the arena (`WorldDocument.StateCommands.cs`).
- **Presentation**: a creation upsert whose new row differs from the installed
  one only in shading (`WorldPrototype.DiffersInShadingAlone`: palette colours and
  materials, the palette keeping its length and every slot its glass) adopts the
  candidate as the server's projection and delivers it. The arena, the rules, the
  solid field and the population stay as they are, and such an edit composes over
  the installed document, so it exports no state section either.
- **Full**: everything else recompiles the rules and reconciles fields and
  screens, and rebuilds each compiled product its candidate reaches (below). A mutation that named no state row (the candidate
  holds the installed state section, compiled to the catalog the arena stores:
  `WorldServer.KeepsArena`) installs the live arena itself, so its key ordinals
  and every value stay, and the validator's seed view and the client mirror,
  which are built once per state section, build nothing. Any other installs a
  replacement (`WorldServer.TryPrepareArenaReplacement`) born with the named rows
  from the candidate (`StateArena.TryCreateSeeding`) that loads every other row's
  live values from the export, cursors, clocks and slot order included; only the
  named rows settle.

What survives an arena install is decided in one place,
`WorldServer.ContinueArena`, by the installing door's `WorldArenaContinuity`:

- **Edit** (a mutation's install of any kind): the rule latch keeps every
  binding's edge bit. A forEach or pool binding names its key by the ordinal the
  live arena interned it at, and a replacement can intern the same names in
  another order (an edit that declares a new key ahead of a latched one), so
  each entry moves to its key name's ordinal in the replacement
  (`RuleLatch.RemapKeys`, called from `WorldRuleHost.ContinueLatches`); the
  interaction latch binds participant indices and keeps its entries. Each scoped replay keeps its
  starting image and tape while every one of its rows keeps its declaration
  (`WorldDocument.SameComposeDeclaration`). The scope binds its rows by name, its
  image moves to the replacement by row and key name (`StateArena.CarryScope`),
  and its recorded hashes still compare, since a row digest folds the row's
  content and not its catalog ordinal (`StateArena.AddRowTo`). An edit that
  re-declares a scope row drops the scope's image and tape, sets its control
  row's `status` to -2 (`WorldScopedReplayRuntime.NoStartStatus`) and names the
  refusal on stderr; the next capture request records afresh and returns it to 0.
- **Reload** (`world.reload`): an edit's continuity, above. The candidate is the
  source's change between the revision the authority holds and the next one,
  merged over the live document (`WorldReloadDelta.TryMergeOver`), so it holds
  the live document's own object for every member and row the change leaves
  equal, on a live run and a replay drive's re-read alike.
  `WorldDocument.ReloadInstallKindOf` names the install by which parts of the document
  (`WorldDocumentInputs.Changed`) are other objects: none installs nothing, state values alone take the value
  install and creations changed only in shading (with shade programs) the
  presentation install. Any other change takes the full install, where
  `WorldDocument.NameReloadEdit` seeds again only the rows whose serialized
  declaration differs from the installed one: the live arena stays when none
  does, and a replacement born with the changed rows carries the rest otherwise.
  Lattices keep their cells, and a row whose draw pass the source changed
  repaints. A reload that changes a part of the state section other than its
  rows, or a section that declares pools, loads whole, as below.
- **Load** (`world.load`, `world.reset`, a history seek, a
  checkpoint restore): the document's state replaces the arena's whether the
  arena is replaced or reloaded in place, so the rule and interaction latches
  start empty, as at boot (an Edge rule whose gate holds over the loaded state
  fires once, as it would in a fresh boot of that document), and every scope
  drops its image and tape. A checkpoint then restores its own latches by key
  name (`WorldPersistence.RestoreLatch`) and its own scopes.

`world.boot.full-installs`, `value-installs` and `presentation-installs` count each
kind, and `world.boot.arena-builds` counts every arena a world builds from a state
section.

#### Which compiled products rebuild

A compiled product is rebuilt exactly when a part of the document it was built
from changed. The parts are the document's root members, with the kits, looks,
placements and state sections split into their own parts
(`WorldDocumentInput`). Every `WorldDefinition` member property notes its part
when read (`WorldDocumentReads.Note`), so a build run inside
`WorldDocumentReads.Begin` learns exactly what it read, and that set is the
product's declaration: nothing keeps it by hand. `WorldDocumentInputs.Changed`
names the parts a candidate holds as another instance than the document it was
made from, and `WorldDocument.PlanProducts` intersects the two for each product:

| Product | Records its inputs in |
|---|---|
| The population | `WorldPopulation.BuiltFrom`: its construction or its last `Rebuild`, and the reconcile of inhabited placements after it |
| The solid field | `WorldSolidField.BuiltFrom`, with what deciding whether the document needs a field reads (`WorldDocument.SolidInputsOf`) |
| The render envelope's fit | the last fit an install ran, valid while no measurer has registered since (`WorldRenderEnvelope.Revision`) |
| The addon host | the preparation that mounted it (`AttachAddons'` `preparedFrom`, or the checkpoint it restored from; a host attached in place of a mounted one, such as a decorator, keeps the mount's inputs), then the last `IWorldAddonHost.TryPrepare` an install ran |
| The machine host | the boot preparation, then the last `IWorldMachineHost.TryPrepare` an install ran |
| The input runtime's owners | `WorldInputRuntime.BuiltFrom`: its construction, every owner it prepared and every `Reconfigure`, never forgetting a part |

A rebuilt solid field that the population would build its contact and
line-of-sight consumers from also rebuilds the population, and a rebuilt
population reconfigures the input owners, which read its bodies and input
catalog. A mutation is planned against the installed document, not the arena
export it composed over: the candidate holds the installed declaration of every
state row the mutation did not name (`WorldDocument.NameStateEdit`), so only the
parts it changed read as changed. The field lattices install on every full
install, in place in the population's one region array, so the solid field and
navigation compiled over it read them whether or not the population rebuilt. A
mutation's full
install, a reload's full install and an undo's install follow one plan; a load or
a reset changes every part; a presentation install fits the envelope alone. The
`[world.products]` line names the changed parts, each rebuilt product with the
parts that moved it, and the products kept; `world.boot.product-plans`,
`envelope-fits`, `solid-builds`, `addon-prepares`, `machine-prepares` and
`population-rebuilds` count them. The line ends with the wall time each step of
a full or presentation install took, in microseconds (`took us envelope …
solids … addons … machines … install …`: the solid field is what contact reads,
and `install` swaps the definition in and rebuilds the rules and the
population), and `world.boot.envelope-microseconds`, `solid-microseconds`,
`addon-microseconds`, `machine-microseconds` and `install-microseconds` sum
them, so `world.counters world.boot` read before and after an edit splits its
authority-side cost by consumer. The presentation's own share (the bake, the
mesh upload, the first frame that shows the edit) is the `sdf.mesh-*` sources'.

The invariant is that no product reads a part it does not declare. It holds by
construction for every read made through a `WorldDefinition` property on the
building thread, and the read table's check (`WorldDocumentInputTable`, run at the
first recording or comparison) refuses a member whose property notes no part or
the wrong one. It stops at three edges. A read on another thread is not
recorded, so no product build forks document reads to workers. A part is a
member, not the fields of a row: a placement move rebuilds everything that read
any placement, and the value install's look-assignment promotion
(`RefreshesLookAssignment`) is still a hand rule for the same reason. Rule
compilation is not planned: a full install validates the whole candidate, which
compiles the rules, until validation narrows (the authoring loop's step 5).

## Local flock steering

`ProduceFlockIntent` consumes the assigned kit's `producers.<name>.flock`
profile. Range, cone, line of sight, candidate/neighbor limits, perception
cadence, and separation/alignment/cohesion/goal/inertia weights are authored
data. Tangent mode uses the body's support normal; volume mode requires a
motion program that consumes vertical input.

`WorldPopulation` freezes positions, orientations, and prior-step travel
before any body advances. The deterministic spatial query limits inspected
candidates, not only retained neighbors. A budget-limited result is nearest
within a rotating sample, not a promise of globally nearest neighbors.
Grids use power-of-two range levels and rebuild lazily from the frozen image;
adding an unused long-range profile does not alter a short-range sample.
Perception updates cache the unclamped neighbor contribution and any sensed
target's observed position. Target selection and neighbors share one candidate
budget over the larger sensing range, with their own scope/cone/sight filters.
Between samples, sensed targets do not silently acquire live position updates.
Explicit designations, route waypoints, headings, and tangent frames blend every
simulation step. Checkpoints carry both caches, cadence residue, observer-local
sample ordinal, and every slot's generation. Slot reuse cannot transfer an old
observation to a new occupant.
An unchanged producer binding keeps its perception cadence across rebuilds;
changing its profile or target source refreshes perception on its next step.

Optional `cohesionAffinity` and `alignmentAffinity` expressions assign independent
relative weights to each retained neighbor: "stay near this companion" need not
mean "follow its heading." Both use the ordinary Fixed postfix evaluator, with
`left` bound to the observer and `right` to the neighbor (`$left`/`$right` for
state-cell keys). Only state-backed facts are admitted; live body,
channel, navigation, and machine facts could change midway through movement and
make an observer depend on body iteration order. A rule-authored belief row
therefore affects the next eligible perception sample, not movement
that already happened. State handles recompile on document
installation even when the population does not rebuild.

An omitted affinity is one. Results clamp to [0,1]; arithmetic failure supplies
zero and increments the failure counter. The shared expression arithmetic refuses
zero divisors and overflow without allocating exceptions; Fixed products and
quotients retain nearest/ties-to-even rounding, and Int division truncates toward
zero. Affinity zero excludes that neighbor
from the corresponding weighted mean, never from separation or collision. All
retained neighbors still spend the same perception budget; the engine does not
scan farther until it finds a friend. Weighted means are normalized before the
outer flock weights apply, so equally scaling every nonzero affinity does not
reduce term strength. An unwritten belief row reads its authored initial value;
nothing creates reciprocal friendship.
See the [authoring example](../Puck.World.Schema/README.md#keyed-belief-rows-and-flock-affinities).

`world.flock` describes profiles and work; `world.budget` repeats the structural
cost, including movement-domain checks/refusals, affinity evaluations/failures,
and conservatively charged affinity work. Affinity expressions share the world
rule work ceiling, including indirect scans and the worst-case simultaneous
initial sample of every body. No counter affects decisions.
An optional `movementDomain` names a volume or medium navigation domain. Its
root-centered `agentRadius` must enclose the kit's collider, including local
offsets. Every integrated locomotion step is checked continuously against that
domain, solid clearance, and live medium containment before it commits. A refused
step stops translational momentum without teleporting; the constraint ends when
the producer ends. It is not pathfinding or recovery: a displaced/outside creature
may remain stranded. Later impulse overlays, body contacts, tethers, and authority
teleports are separate physical/authority operations, not silently cancelled by
this locomotion constraint. Surface-domain constraints are not implemented here.
Flock weights alone imply no containment, remembered belief, shared routes, or
obstacle avoidance.

## Gravity fields

`WorldGravityField` is the one authoritative gravity evaluator. It gathers
bodies in stable entity order, runs the selected global solver once, adds the
uniform acceleration, then folds matching compiled local areas in stable
priority/authored order. Local areas remain fixed-point and placement-relative:
static rows use authored pose, while attached rows refresh through
`WorldPlacementAttachment.TryResolve` before the tick's solve. Per-entity
participation is separate from vector magnitude, so a zero Replace, exact
cancellation, or radial center suppresses kit fallback, while a body outside
every area in an areas-only document retains it. The same participation verdict
gates gravity-derived ambient orientation when a body crosses an area edge and,
under the surface-following body-frame policy, gates contact-normal orientation.
`gravitationalConstant > 0` runs the global body-source solve even with no
static attractors. Composition additions saturate per Q48.16 component instead
of wrapping, and a later Replace remains an ordinary assignment.

## Navigation

The A*/shared-search kernel—`Puck.Physics.Navigation.NavigationRuntime`—is
Physics vocabulary; see [the navigation reference](../../docs/reference/physics.md#navigation-kernel-navigation)
for the algorithm, the swept-agent edge proof, and the shared-tree checkpoint
shapes. `WorldPopulation` owns the document seam: `CompileNavigationDomains`
(`WorldPopulation.Navigation.cs`) compiles each authored `navigation.domains`
row into a `NavigationDomainInput` once at resolve time, mapping the
document's own kind/connectivity enums onto the kernel's, and
`NavigationMediumFieldAdapter` bridges `FieldLattice` to the kernel's
`INavigationMediumField` seam so a medium-kind domain never needs the
lattice's own representation. `FindCheckedRoute` searches one route across the
domains (`NavigationRuntime.FindRoute`) to a cell or a place
(`WorldNavigationPlaceGoal`, a region's volume) and stands the default seat
kit's body along it in the contact field, the read-back `world.navigation
route` prints; `TryRouteEndpoint` picks a route's start. When the live contact
check blocks a graph route, the command reports `status=obstructed` and keeps
the path and first blocked sample for inspection.

`WorldNavigationAreas` (Schema) compiles `navigation.areaTypes`, `areas` and
`profiles` once into the kernel's `NavigationAreaSet` and one
`NavigationCostProfile` per profile; `CompileNavigationDomains` maps each
domain's `area` to its type ordinal. A navigated producer's compiled
`FixedBodyTargetSource.NavigationProfileIndex` selects the profile its route
search (`Domain.FindPath`) or goal field (`PrepareGoalField`,
`ReadGoalFieldTarget`, which key the field by goal and profile) prices areas by.
`WorldDocumentNavigation` compiles the same areas from a delivered document, and
`world.navigation route … profile:<name>` prices a checked route by one.

Navigation plans against the static part of the contact provider the bodies
collide with (`NavigationGeometry` in `WorldPopulation.Resolve.cs`): the analytic
set's `WorldColliderSet.StaticField`, or the field provider's
`WorldSolidField.StaticField`, both without the attached solids that move each
tick, so a planned route and a walked one meet the same surfaces and a bake reads
geometry that never changes. No world compiles a solid field because it authors
navigation rows (`WorldTargetSelection.RequiresLineOfSight` does not count them).
A domain bakes off the authority's tick: its bakes start on the thread pool at
install when a kit's target or flock names a domain (`NavigationBakesAhead`), and
`world.navigation` starts any left and holds its session until they finish rather
than baking on the pump. A tick, read-back or checkpoint restore that needs a
domain whose bake is still in flight waits for it; one whose bake never started
bakes on the spot. A rebuild keeps a domain's bake when the geometry part it read
compares equal (the kernel reference has the rule).

A domain's optional `parent` resolves its local origin and X/Z axes through the placement frame compilation;
surface probes remain vertical. `world.navigation` includes the resolved origin and yaw. Moving a court thus
rebuilds the domain in its new frame. This is not incremental SDF invalidation: an unbaked domain is retained
without a proof, and a baked one only when the
replacement solid query proves every cell, clearance probe, and static edge query unchanged; later off-grid segment
checks use the replacement query, and medium domains require the same field provider and synchronized revision.
Capacity changes rebuild as well. The [granary board](../../worlds/debug/granaries.md#reading-the-board)
combines these frames with preserved dealt instances and guarded reflow.

Changing a navigation definition, or an edit whose proof affects that domain,
clears a body's local route cache; a retained domain keeps its route, and a goal
field whose network keeps the same domains stays resident. Clearing designations, switching producers, or transferring authority still clears a body's local route cache
(`BodyNavigationState`); the checkpoint entry's `EntryNavigationSection` carries the
domain, goal cell, waypoint cursor, status, and expanded-node count, `EntryRouteSection` the path, and
`WorldAuthorityCheckpointCodec` validates every domain, node, waypoint,
status, and budget before restore. A follower of a `shared` domain
(`WorldPopulation.ReadGoalFieldTarget`) carries none of that: each tick it
locates itself and its goal in the domain's network and reads its next step from
the goal's field (`NavigationRuntime.GoalField`), so its entry holds only its
domain and status, and goal fields stay out of checkpoints and hashes. The
authoritative state hash includes producer-domain and route state.
`world.navigation`, `body.targets`, and `world.budget` expose occupancy, state,
expansions, resident goal fields and their last tick's work, the current
followers' simultaneous-replan ceiling, and fixed workspace bytes; `$nav:` rule
facts (`hasPath`, `active`, `arrived`, `remaining`, `unreachable`) read the same
live status.

**Mutations, the journal, and undo.** A `WorldMutation` applies by composing a
candidate document, revalidating the WHOLE document through
`WorldDefinitionValidator`, and only then swapping, journaling, and rebuilding
the changed section's derived state; a failure rejects loudly and changes
nothing. The journal is the document's edit history over its base and the undo
engine: `world.undo` marks the acting principal's own last edits undone (source
edits whose reload it submitted and mutations it submitted,
`WorldJournalEntry.Authored` and `Author`), restores the loaded base definition
and deterministically replays every entry not undone—no per-mutation inverse
exists. `world.redo` clears the mark in place, and the principal's next edit
discards what it could redo. Either is refused by name, naming the row and the
other principal, when a later edit by another principal changed a row it would
change. An entry the World applied itself (`Principal.World`'s sweeps,
searches, field writes and rule effects, or a scoped replay or addon guest
acting in a principal's name) is replayed, never undone, and folds into the base
once no undo can reach it (`WorldPersistence.FoldJournal`).
`world.save` writes the authored document with the session's own changes folded
in, and compacts the journal (the saved definition becomes the new base).
`WorldSessionCapture` folds what the server owns: the peer-source default into
an authored `bodies` section, the machine host's named declarations, magazine
selectors into their authored screen rows, and every moving authored `state`
cell. A section the document omits stays omitted, and one the session left
alone is written as authored. `world.reset`/`world.load`/`world.reload` are ONE
rebuild-and-swap mechanism (`WorldDocument.ApplyRebuild`) over three document
sources—the server's own base, a different file, or a re-read of the
current origin. Load and reset re-seed the runtime grants and participant
registers and require fresh input attachments. A live reload retains existing
participant registers by name/kind and births newly declared registers. It keeps
the authority and sessions when the authored grants and admission policy are
unchanged; a policy replacement re-authorizes them. Input recompilation keeps
only unchanged action/source meanings, translates their hold origins by logical
name, and clears partial matches at its epoch boundary. Replacement selectors
are checked against staged register values before installation, so a forbidden
current tuple refuses the whole replacement. The `dirty` count in `world.status`
is the journal length.

Reload submissions carry a `WorldReloadDelta`, not the composed document: the
change between the source revision the authority holds
(`WorldServer.SourceRevision`) and the next, cut from member bytes
(`WorldReloadDelta.Between` over `WorldDefinitionMembers`). Each moved root
member travels as its `WorldDocumentBasis.Diff` delta, proved to merge, or whole
when its delta cannot reproduce it; both revision pins ride beside the patch. The
Rebuild payload cap remains 16 MiB.

Revision pinning streams canonical UTF-8 through a reusable block into
SHA-256. Compiled-world headers use the same sink for the indented document
including its final newline. Compiled definitions validate and parse UTF-8
directly from the chunk. A delivered member keeps its bytes. For a typed member the sender
materializes the payload when a recipient requests it. When a root list or a
section's row list keeps its unique string IDs in order, reload compares
canonical rows and builds full trees only for the changed rows. It checks
each delta by merging it back. A change of order or identity, or a delta
that fails that check, takes the full member through the general merge.

A live Load or Reload is prepared off the authority's tick and gate. Its
submission captures what the candidate alone decides from
(`WorldRebuildPreparation`: the source revision, the live document, the operator
check, the proof transport and the machine catalog), and a host that prepares off the
tick (`WorldServer.PreparesRebuildsOffTick`: set by a job pool with workers, as on
the desktop, and by every silo row, which has none) runs the preparation as a job on
its job pool (`WorldRebuildPreparations`, one `BackgroundBuild` per rebuild); the drain at the start of each tick's pending ops
takes finished ones, oldest first, so a prepared rebuild enters the buffered ops at
a tick boundary as a submission arriving then would, and the tape records it where
it applies. The replay drive and a history seek prepare inline
(`EnqueueRebuild`), so a re-drive installs at its recorded tick. A reload's
preparation reconstructs the next revision (`WorldReloadDelta.TryReconstruct`,
which shares every member and keyed row the change leaves equal with the held
revision), merges it over the live document (`TryMergeOver`: the source wins each
row both changed, and the verdict names it), classifies the candidate
(`WorldDocument.ReloadInstallKindOf`) and validates it as its kind needs, admitting
a full install's candidate once with the neighbour proof and the machine catalog
(`WorldDefinitionValidator.TryAdmit`), whose programs `ApplyRebuild` adopts
(`WorldDefinitionAdmission.AppliesTo`) instead of validating again. `ApplyRebuild`
takes the preparation while the revision and the live document it was merged
against are still the authority's, and merges again on the tick otherwise, so an
install between preparation and apply does not refuse a reload. The named refusals
are `world.reload.stale-base` (a delta cut from another revision),
`world.reload.target-mismatch` (one that does not reproduce its pin),
`world.reload.delta-invalid`, `world.reload.delta-unrepresentable`, and
`world.rebuild.preparation-failed` for a preparation that threw. A rebuild still
preparing when the activation stops or retires is refused, never checkpointed.
Wire shape validation excludes a client-supplied reconstructed document on Reload;
only the server fills it. The success echo prints the members changed, delta and
complete payload bytes.

Replay records the source pin and rereads that source, not the patch: the drive
reads the file as an edit and runs the same cut and merge against its own
revision and live document. The undo journal records the accepted file edit
as an overlay. Undo replays the retained entries over the journal base, reading
again only the rows each patch names (`WorldDefinitionMembers.ApplyPatch`), and
the checkpoint retains the source revision separately from that base.
`WorldPresentationRows` delivers the changed creations and shades to a
primed client. Values cross in the changed rows of the next snapshot unless
the change also alters what the recipient's scene discloses.

By default, `WorldHostDefaults.DefaultJournalDepth` bounds the document
edits available to `world.undo`. Explicit zero retains unbounded history.
`WorldServer.FoldJournal` folds older entries into the document
base on each completed tick, with the World's own entries ahead of the first
edit it leaves. A request past the retained horizon reports the depth. Arena turn undo keeps its own byte limit in `StateArena.ConfigureUndo`.
The document edit journal contributes to the checkpoint's server section
and overall byte limits.

World-rule failures accumulate in the evaluator's ledger, one entry per
category. The first occurrence is narrated; repeated Level-rule failures only
increment their counter. `world.rule.failures` reports the count and latest tick/rule/effect/reason.
The installed rule compilation retains one lazily computed `WorldCostReport` and
hazard list. Console reads and search planning reuse its work sheet;
`world.rule.hazards` uses the installed programs without compiling them again.
Installing a replacement definition replaces these results. Construction reuses
its validation's programs and pinned tables: a loader settles state rows before
admission, and a constructor handed no receipt settles before admitting for
itself, so settlement never produces a definition the receipt does not name.
Reference-cycle evidence remains incomplete,
so unresolved bounds stay explicit and the current heuristic admission policy
remains active. See abstract-machine costing.

File/DSL boot, local instance construction, the hosted activation read and checkpoint restore carry an
operation-owned local admission result into machine preparation and rule installation. A spawned instance
hands its receipt over when it names that exact document and the catalog the row's own machine host
validates against, and otherwise leaves construction to admit. The receipt's ownership
and validity requirements are documented in [World.Schema](../Puck.World.Schema/README.md#the-rules-documentthe-per-body-action-primitive-one-level-up).
Post-build wiring completes the loader's environment checks after command services
and neighbour transports compose.
Construction settles clocks and inverse boards from its initial arena, then installs
that arena directly. Replacement arenas use the same search-narration wiring, so a
finished job whose output mutation refuses remains visible after a document change.

Rule/interaction installation is also guarded by a static aggregate work budget,
reported beside evaluation slots in `world.budget`; dynamic body-index keys use
a prebuilt string cache on the evaluation path.

**Lifetime sweeps.** Four per-tick passes run side by side at the end of
`WorldTick.StepCore`, each firing ORDINARY mutations under
`Principal.World`'s structural exemption so recovery is journalled rather
than a bespoke erase: `ReclaimExpiredEscrows` (an unaccepted ownership offer),
`WorldTransferEscrow.ReclaimExpired` (an unclaimed destination reservation),
`SweepContributionTenure` (`WorldTick.Contributions.cs`—a presence-tenure
contribution slot whose watched `adjacencies` row has read dropped past the
slot's own `graceSeconds`; the slots are indexed by watched link once per
document revision and the armed deadlines ride a `WorldDeadlineTable`, so a
quiet tick reads one liveness verdict per distinct link and no placement row —
`WorldTick.TenurePlacementReads` is the read-back), and `WorldPopulation.ReclaimExpiredParks` (a
disconnected seat or peer past its reconnect grace). `SweepDeadlines`
(`WorldTick.Step.cs`) runs all four as one step beside rules, each off its own
sorted `WorldDeadlineTable`, so a tick with nothing due pays four front
comparisons and walks none of the four collections. Then
`SweepPlacementResponses` (`WorldTick.Responses.cs`—right after `StepFields`, so it reads this
tick's own lattice writes: the first `WorldPlacementResponse` entry whose
condition holds at a placement's coupled cell becomes its prototype; a booting
document is born with its state entries settled,
`WorldStateSettlement.SettleResponses`, so its first frame already shows them) and
`SweepPlacementDeals` (`WorldTick.Deals.cs`—right after the response
sweep, so the rule frame has folded and a cell a rule wrote this tick deals on
this tick: each placement carrying a `WorldPlacementDeal` is a template whose
children follow its keyed row, one `UpsertPlacement`/`RemovePlacement` per
arriving, leaving, or re-variant cell, every template's folded into one `Batch` a
tick under `Principal.World`, so however many templates re-deal the tick
composes and validates the document once, and, being the World's own, it raises
no edit echo; a child keeps the slot it was dealt, its `position` holding only
its displacement from that slot, and a new cell takes the lowest free one; the sweep returns at once when the installed
document is the one it last left, and skips a template whose row, variant
row, and own row are unchanged before reading its children, so a quiet tick
allocates nothing; read back with `world.placements`). Escrow
reclaim, transfer expiry, and park teardown are all driven by a
`WorldDeadlineTable<TToken>`—entries sorted by due tick, drained from the
front, so a tick with nothing due pays for one comparison rather than a walk
of every row, lease, or population entry the owner holds; ownership and parks
rebuild their table only when the document (ownership) or `WorldPopulation`'s
own revision (parks) has moved since the last rebuild, and the transfer
table is kept incrementally in sync with `WorldTransferEscrow`'s own lease
table. The contribution sweep still walks every placement each tick—it has
to observe a live adjacency link dropping, which the document cannot reflect
—and reads link liveness through `WorldServer.TryLinkLiveness`, which pairs
`WorldEventFeed.LinkStalenessTicks` with the row's compiled
`livenessGraceSeconds`; its retraction defers, rather than proceeding, while
the slot's inhabitant is drive-possessed. Every recovery mutation is journaled, so an undo of an author's edit replays it rather than losing it.

**Steady-state performance contract.** The per-tick pipeline—intent fold,
sim step, snapshot emission, binding resolution—allocates nothing; document
and JSON work is confined to the boundaries (load, save, and mutation
application), and a mutation rebuilds only the changed section's derived
state, never the whole document's. The binding half of that claim carries one
documented bound: `InputRouter` folds a signal's per-command memos in a stack
buffer sized for 32 bindings on one source, far above what one page plus the
host plane authors, and a signal that exceeded it would fall back to a heap
buffer for that fold alone.

## Field lattice

The reaction integrator—`Puck.Physics.Fields.FieldLattice`—is Physics
vocabulary; see [the field reference](../../docs/reference/physics.md#field-lattice-fields)
for the reaction kinds, paint fills, medium-coupling geometry, and checkpoint
shape. `WorldPopulation` owns the document seam:
`WorldPopulation.CompileFieldLatticeInput` (`WorldPopulation.Resolve.cs`)
flattens the already-compiled `WorldFieldProgram` (Schema—the typed
executable reaction IR over `StateHandle`s) into a `FieldLatticeInput`,
mapping field handles to ordinals and `WorldFieldWriteOp` onto the kernel's
own enum, so the kernel parses no document; the companion `WorldFieldsSection`
otherwise remains authoritative for topology, cadence, paint, and
presentation.

`WorldTick.StepFields` runs after the rules (so a tag a rule wrote this tick
is what an `emit`/`expose` reaction reads this same step) and before the
snapshot (so the step's cell writes ride this tick's delivery), on the
lattice's own `stepEveryTicks` cadence. `WorldServer` is the
`IFieldLatticeHost`: `ReadScalar`/`AddScalar` resolve through
`ReadScalarSlot`/`AddScalarSlot`, the SAME `WorldStateReader.TryRead` seam
every other state read uses, and `AddScalarSlot`'s write lands through the
ordinary `UpsertStateCell` mutation (`Principal.World`, journaled and replayed by an undo),
never a bypass—a season row a rule writes and a reaction reads
can never disagree about the value. `WorldTick.Responses.cs`'s
`WorldPlacementResponse` condition resolves its scalar the same way, by row
name, since a response trait is authored outside the compiled reaction
program and carries no precompiled handle.

Cell values are checkpointed (`FieldLattice.Checkpoint`) and delivered as
lattice runs on the snapshot (`WorldSnapshot.Fields`, every cell on a primer)—never
document rows, so nothing journals them directly;
`WorldAuthorityCheckpointCodec` owns the wire encoding. A whole-document
rebuild may replace compatible reactions in place without resetting cells,
deltas, revision, or checkpoint shape (`FieldLattice.CanInstallInput`/
`InstallInput`); adding/removing a lattice or changing topology, cadence, or
a field envelope refuses and asks for a host restart. The `world.fields`
read-back includes installed node order, dependency edges, and cell/body pass
counts.

## Simulation authority

Every entry in the entity table is a simulated player advanced on the server
from a `PlayerIntent`—no entity is pose-driven, and poses are never accepted
from outside the simulation. Drivers (seats, console verbs, addon guests,
authored producers, replay tapes) only produce inputs; poses flow out through
the tick snapshot. Simulation state is `Puck.Maths` fixed point and exact
engine-tick durations throughout—no wall clock, no RNG, no float. That
determinism is a design contract verified by running and by the replay verbs
below; no build gate enforces it for this game (see `AGENTS.md` rule 3).

A body's pose is always six-degrees-of-freedom (a `Vector3` position and a
quaternion attitude); its body motion program (`grounded` or `free`) decides how an
intent integrates. Ways of moving are DATA: a `WorldKit` row in the world
document names a motion program, tuning, producer parameter maps, and action bindings, and
entities distribute across kit rows by the document's assignment policy. A new
way of moving is a new row, not an engine enum.

Each entity carries one `IntentSource`—what fills its intent gaps between
scripted tape segments: `live` (the submitted stream), `idle` (hold still), or
`producer:<name>` (an authored producer program declared by the selected kit). The per-tick merge rule is
tape > submitted > producer > zero.

A producer run that throws is the body's fault, never the host's
(`WorldBody.ProducerFault.cs`): its operations write only the run's scratch, so
the run is refused whole, the body holds still for it and its producer state is
unchanged, and the next run tries again. The population narrates each
transition once on the `body.producer` channel, faulted and recovered, and
`body.where` reads `producer=faulted(...)` while the fault holds.

## The entity table (`WorldPopulation.cs`, `WorldBody.cs`)

A world holds its authored `bodies.capacity` of authoritative bodies, bounded only
by the body-index format (`WorldBodiesLimits.IndexLimit`), of which indices 0–3 are
the reserved local seats and the rest host simulated stand-ins and network
peers. The client reserves 128 full-detail catalog rigs and represents later
active indices with one-instance coarse capsules, keeping the worst-case SDF
program under its fixed instruction/transform ceilings. `WorldBody` owns one entry's integration, pose, tape, motion row, and
action-state machinery—including its live `Scale` multiplier (`WorldBody.Scale.cs`),
1 unless `bodies.scale` names a `state.body` Counter register carrying this
body's size; `WorldPopulation.SyncBodyCells` resyncs the `Scale` of each body
whose register was touched (`ArenaLaneTouches`: a write in a scope or out of
one, and a rewind) at every state transaction's commit and once a tick after
the world rules, and every active body's at the same `Install`/admission choke points
`WorldGrants.SyncState` resyncs its own drive-gate index at (construction,
every `Install`, every seat join/peer admission, `RestoreCheckpoint` after
`WorldPopulation.Restore` reconstructs each body's captured scale and selected kit before its latches, a
detached-seat/peer transfer restore, and an escrow landing that has loaded a
traveller's carried registers), so a reused population slot—or a
body a checkpoint restore or transfer just minted fresh—never inherits a
previous occupant's value nor sits at the unscaled default the register itself
disagrees with. An in-place crossing through a pair of two sizes writes the
register (`WorldServer.TryApplyInPlaceCrossing`), refusing by name a size outside
the register's envelope, and a crossing to another world carries it by name in
the commit's action continuity. The same resync resolves each body's kit and look from the kit
and look assignments' `select` registers (`WorldPopulation.SyncBodySelections`,
which also runs once a tick right after the world rules and when an escrow
landing has loaded a traveller's carried registers): the selection outranks the
entry's `KitIndex`/`LookIndex` and the seat kit in `ResolveKitIndex`, a body
whose kit moves recompiles in place with its slot-lane registers untouched, and
a moved kit or look bumps `Revision` so the client re-latches the stamp
([schema](../Puck.World.Schema/README.md#kit-and-look-selected-by-a-bodys-register)).
A crossing of a portal pair of two sizes writes the row:
`WorldServer.TryApplyInPlaceCrossing` multiplies the body's cell by the pair's
scale (`WorldFrameIsometry.Scale`, the counterpart face's width over the
source's) and publishes it before the next step, refusing a world with no row
or a size outside the row's envelope. `Scale` multiplies the kit's
shared collider volumes about the body's own root (never mutated in place—
a per-call scratch span, scaled only when `Scale != 1`), the resolved move
speed, authored launch and impulse velocities (`setVerticalVelocity`,
`planarImpulse`), a screen's or tabletop's engage radius
(`WorldBody.EngageReach`), hold probe height/standoff/reach, a hold's own gravity
fall/rise and its vertical-channel envelope (including a medium's idle/settle
target), a wall hold's travel speed, and a
pull's own rate (`WorldBody.Hold.cs`); a turn rate does not scale, an angle
being the same at every size—a shrunk body's fall and depenetration stay
proportionally gentle rather than free-falling one tick of full-scale gravity
into a collider whose own contact skin margin it can no longer absorb; the
client reads the same row live and folds it into the rendered rig and the
seat chase camera's orbit distance and look-at height, so a shrunk body stays
framed rather than shrinking to a speck on screen. Body-vs-body contact
(`WorldPopulation.ResolveDynamicContacts`), overlap events (`WorldEventFeed`),
the cross-boundary continuum trajectory (`WorldBody.ApplyContinuumTrajectory`),
the adjacency sweep's local side (`WorldAdjacencyContactField`), and a rigid
body's own contact generation (`WorldBody.ProbeRigidSurface`) all read each
body's scaled collider volumes now, so a shrunk body's contact with another
body agrees with its contact with the world. The one residual gap: the
adjacency sweep's remote side still reads a neighbour authority's unscaled
shared collider, because a delivered `EntitySnapshot`/`IWorldAdjacencyNeighbour`
carries no per-entity `Scale` on the wire yet.

A placement's `Inhabit.Count` (`Puck.World.WorldPlacementInhabitCount`) is
either an authored literal or a cell reference (`{"row", "key"}` naming an Int
`state.world` row)—the spawner primitive a rule-written cell rides. A
literal-count placement grows/shrinks under the ordinary structural
`WorldPopulation.ReconcileInhabitants` pass, exactly as before; a cell-driven
placement is skipped there and starts every structural install (boot
included) with zero live bodies, admitted only by
`WorldPopulation.ReconcileInhabitCounts`—called from
`WorldDocument.InstallRuntimeStateValue` on every state-only mutation apply, so
a rule's end-of-tick fold reconciles on the same tick it writes the cell. The
method caches the last raw value it resolved per placement ordinal and skips
a placement whose cell has not moved, so an unrelated state write (or a
document with no cell-driven inhabit facet at all) costs one bounded array
scan and no allocation; a structural install invalidates the whole cache,
since a placement's ordinal can carry a different row reference after a
reorder without its overall count changing. Growth claims the highest free
slot in document order (mirroring the literal path); shrink retires the
lowest surviving index that is not a seat's own claimed body
(`Entry.Admission.RemoteHuman`), so a possessed inhabitant never gets torn out from
under its player. The resolved count clamps to the tighter of the world's
peer capacity and the distribution's own sample count, echoing the clamp on
the `world.placement` narration channel (`count <n> of <cell> (clamped by
<bound>)`) when it actually bites. Bodies advance against the one contact-resolution seam
`IContactField.cs`, which has two providers: the analytic `WorldColliderSet`
(document-derived convex colliders) and the SDF-backed `WorldSolidField.cs`.
Both include solid scene rows, screen frames, and the shapes emitted by solid
creation placements. The field compiles those surfaces into one fixed-point
signed-distance program. A world authoring `collision.gridCellSize` reads that
program through `SdfBandedFieldEvaluator` over an `SdfDistanceGrid`
(`Puck.SignedDistance.Queries`): exact inside the contact band—the largest
kit collider extent at the scale row's ceiling, plus the contact skin, plus the
grid's slack—and the grid's corner bound beyond it, so a contact sample,
sphere cast, ground probe, or sight line in open air reads one corner instead
of marching every solid. The grid covers every finite instance bound padded by
`WorldSolidField.GridPadding`; the census's `SolidBakeHash` folds the program's
field key, the cell size, and the contact reach, a `SetCollision` edit that
keeps the cell size keeps the grid, and kit and bodies-row edits rebuild the
field because the band derives from them (a whole-row upsert of the scale row
itself takes effect at the next solid rebuild). `world.collision.status` echoes the
cell size, corner extent, baked corner count, band, and hash. The field provider proves each
moving body's step clear before its contact solve, by a certified sweep over the exact program's
bounds together with those of any field lattice's solid columns (`FixedFieldContactSolver.ResolveSweep`,
counted as the `physics.sweep` work source). The analytic provider emits isotropically
scaled spheres, circular cylinders and Boxes with their surfaces. A Box's
fillet is its authored `rounding` (none makes it sharp), the radius the renderer
draws, retaining the authored flat-face extents at every yaw. Chamfered Boxes
use the exact lifted-profile support map at every bevel depth, and
Superellipsoids use their Lp surface, including the chair seat and back.
Circular Cylinders collide as drawn, sharp, rounded or chamfered
(`FixedCylinderContact`). Other finite primitives retain their oriented
bounds, and a solid screen collides as its drawn slab, turned and rounded as it
is stamped (`WorldColliderSet.ScreenCollider`). Smoothing and boolean
carving remain approximations there. See [contact geometry](../../docs/reference/physics.md#contact-and-rigid-body-kernels)
for the queries and remaining approximations. A solid row participates in simulation, which is why
mutating scene, screen, creation, or placement geometry is a real authority
widening.

A non-seat body sleeps once its program has produced no motion and it has
received no intent for `bodies.sleepAfterSeconds` (`WorldBody.Sleep.cs`;
0, the engine default, never sleeps; the standard authors half a second in
`worlds/standard/kits.puck`, which the debug world's bodies take). A body
whose source names a producer counts idle only while that producer is at rest:
its last run answered the neutral intent, moved none of its own state and read
nothing that can change without waking the body (`WorldPopulation`'s
`ProducerRests`). A citizen standing at the point its errand names rests; a
producer that reads another body, follows a curve, flocks, is still routing or
was refused a route does not, since its answer can change with nothing to wake
it. Every wake withdraws the rest (`WorldBody.WakeUp`), so a woken body counts
idle again only after its producer's next run. A producer that stands down
(`holdProducer`, possession) rests until the reason changes, which wakes the
body. `WorldPopulation.AdvanceSimulated` skips a
sleeping body outright—no producer staging, no field-input sampling, no motion
program, no contact solve—until something wakes it: an adopted intent (tape,
submitted, or producer), a hard teleport, a transfer, a targeted effect, a
designation written into one of its own registers, a parked peer resuming, a
kit recompile that changes its program, holds, tuning or collider, or a
contact-field change that reaches it. Idle sleepers settle field changes with
the parked rigid islands (`WorldPopulation.SettleIdleSleepers`): a bounded
change wakes only those whose bounds, grown by the margin below and their own
hold reach, ground snap and step height (`WorldBody.IdleFieldReach`), meet its
box, and the rest observe the new `WorldPopulation.ContactFieldVersion`; a
sleeper whose observation lags it wakes on its own. That version sums
three independently-increasing counters—a document install/adjacency
reconfigure, `WorldColliderSet.RefreshAttached` finding an attached row at a
new pose, and each field lattice's `BodyReadRevision`, which moves only for a
cell a body reads (a medium cell, which a body floats against, and a solid cell
when the field provider unions the lattices' solid columns; a store or a solid
under the analytic provider never moves it)—so an unchanged sum proves none of
them moved since a sleeping body last observed it. A parked rigid island wakes
on that bump only where the change can reach it
(`WorldPopulation.ObserveContactFieldChange`): attached rows that moved fold the
box their colliders swept (before and after the move,
`WorldColliderSet.TakeAttachedChange`), a region whose body-read cells changed
folds its read bounds (`FieldLattice.ReadBox`: the coupling
volume grown by a solid's two-cell reach), and only the sleepers whose
broadphase radius, grown by the contact reach (two contact skins and a
fixed-point step, `FixedWorldCollision.ContactReach`) and a rigid support
probe's travel (`collision.bodyContacts.rigidSubstepMinimumTravel`), meets that
box wake. The lattices' own step is settled right after `WorldTick.StepFields`
(`ObserveFieldSteps`), so a tick ends with no sleeper behind its lattices. A
response swap (a door) that rebuilds the analytic set wakes, and clears the rest
latch of, only the rigid bodies within that same reach of the changed rows'
colliders (`InstallResponseSolids`, old and new colliders, and whatever the new
set reports moved as it places its contact spaces), so only the bodies near the
door probe again. A solid or line-of-sight field compiled beside the analytic
set feeds no contact and does not widen it, and a change the sleepers already
owed is settled first, on its own bound. Every other sleeper observes the new
version without waking; a document install, a half-space, a projected surface's
roots or a field contact provider wakes them all. Waking every rigid island on each change
would cost the debug world about 550 rigid advances a tick against about 70
idle: its hydrology lattice changes every eight ticks and a carrier moves on
every ride. `world.counters
physics.bodies` and `puck bench world` count the advances and the field wakes
and observations.
`body.where` trails
`asleep=<tick>` for a sleeping body (absent otherwise); `world.status` echoes
the population-wide `sleeping` count. A rigid kit's own rest latch
(`WorldBody.Resting`) is a distinct, older mechanism—a rigid body never
reaches this one at all (`Advance` returns before it).

A refused contact sweep (`ContactRefusal`, from `FixedFieldContactSolver`) is a
full block: the body does not move this tick. `WorldBody.SweepRefusal.cs`
captures everything the step writes before it begins (the whole
`WorldBodyTransferState` and `WorldBodyIntegrationResidue`, with the pose and
the contact facts both leave to re-derivation) and restores it for a walking,
rigid or carried body, so the body reads exactly as it did before the tick. The
snapshot is scratch the population owns (`WorldBody.StepScratch`), not body
state: a partition's bodies step one at a time, so each step captures into its
partition's one scratch and reads it only until the step ends, and the serial
partition and the seats capture into the population's own
(`WorldPopulation.Partitions.cs`, the kit advance split); the buffers are
reused, so steady state allocates nothing. A
walking body's refused step withdraws the outputs it emitted, and an arriving
body keeps the pose it was installed with. A body refused this tick
(`WorldBody.SweepRefusedThisTick`) is immovable until `CompleteStep` ends the
tick: the pair passes resolve its partner against it as static, a tether does
not pull it, and no carrier is corrected through it. A carrier is never handed
a correction from a sweep that held its body for want of proof
(`ContactResolution.Unproved`) either: only a proven contact corrects a carrier.
`WorldPopulation.CompleteStep` narrates each transition once on `body.sweep`
(refused, then recovered), and `body.where` trails `sweep=refused(<reason>)`
while the refusal holds (absent otherwise).

Checkpoint restoration preserves the sleep tick, any partially accumulated
idle floor, and a pending contact-field wake. It records whether the body's
field observation was current, rather than depending on a process-local
counter surviving reconstruction. Ordinary transfers still wake the body.
Rigid islands retain canonical membership, non-rigid support dependencies,
solved gravity observations and pending collision discovery work. Restore
retains those dependencies and observations only for surviving bodies; losing
a support or any rigid island member wakes the remaining component. A remote
human retired under zero reconnect grace cannot leave orphaned sleep metadata.

The pre-integration roster fixes which bodies integrate that tick. A rigid
body woken after that snapshot joins the contact solve immediately with empty
per-step support scratch and zero elapsed hold time; it first integrates on
the next tick. An arriving pair wakes its sleepers before noting fresh pair
support. A late wake queries the static field at its current pose before the
support-aware pair split and contact finalization, so its floor can still block
a downward correction. This boundary applies equally to live and restored
bodies, so no grounded fact or rest hold can depend on transient pre-sleep
contact scratch.
The checkpoint codec carries this continuation state, identity-owned
record snapshots, and generation-qualified rule latches. It refuses older envelopes.

A slot's checkpoint entry is its sections and a tail
(`WorldPopulationEntryCheckpoint`). A section (`IContinuationSection<TSelf>`,
named by `WorldContinuationSectionKind`) is a `[WireRecord]` whose codec the
wire record generator writes from its declaration, as static functions of the
section alone, so its digest cannot read state outside it. The field order of
`WorldPopulationEntryCheckpoint` (and of `WorldBodySections` within it) is the
one statement of a slot's sections and their order: the generated entry codec
writes and reads in it, and the generated `Walk` the continuation fold visits
follows it. The tail (`WorldPopulationEntryTail`) holds
what no section does: whether a resting body had observed the contact field as
it stood, the profile, and the register values the arena owns.
`WorldBody.CaptureSections` builds a body's sections from its fields and
`WorldBody.RestoreSections` writes them back, the medium facts included, so a
restored body answers `inmedium` as the captured one did before it next
advances.

A slot's continuation digest folds its folded sections' digests and nothing
else (the rendered look is captured and never folded). The population's fold
(`WorldPopulation.AppendContinuationHash`) folds the slots into segments and
then, beside them, one bit for the parked rigid bodies' shared observation,
each asleep kit body's own, and each profiled slot's projection by content, so
an identity edit that writes no body still moves the hash. A replay scope's
fold takes each named body's slot digest and the digest of its whole tail.
`world.counters world.tick` counts each section's encodes and bytes
(`WorldTickWork.SectionEncodes`, `WorldTickWork.SectionBytes`).

A body keeps some sections behind state holders (`Puck.State`'s `Versioned<T>`,
`VersionedArray<T>` and `VersionedRecord<T>`), which is the only place their
state is stored: the two Input sections, the Action section, the lanes'
recency clocks, the staged register writes, the staged durable input and the
script actors. A write goes
through the holder's write side, which moves the section's version and notes
the body's slot in the population's `SlotNotes`. A fold asks each holder for
its digest (`WorldBody.HeldDigests`) and folds that in the section's place, so
a section that did not change is neither captured nor encoded: the holder
answers from its cache while the version stands, and after a write that left
the content as it was. `WorldTickWork.SectionFilteredCompares`,
`WorldTickWork.SectionComparedBytes` and `WorldTickWork.SectionUnchangedEncodes`
count what those reads did. A full recompute
(`WorldPopulation.AppendContinuationHash` with `recompute`) captures and encodes
every section and reads no cache; `WorldStateHashComposition.DescribeStaleDigest`
compares the two and, when they differ, names the slot and section whose
holder handed out a stale digest.

Body-frame policy is compiled separately from that provider seam. Every body
uses opposed solved gravity (or the contact field's ambient up fallback) as its
ambient frame. Authoring `GradientDerivedUp` additionally selects
surface-following: a measured walkable support normal may orient a grounded
body. Without it, the normal remains a grounding fact, so a rounded lip cannot
silently pitch the body. A live collision rebuild installs the new policy
beside the new provider; the adoption rule is authoritative on the next step,
and a defined new ambient direction reseats the held axis then.

Under a solved field a support grounds a body only where the field presses the
body onto it within the walkable slope (`WorldBody.FieldHoldsOn`), so a floor a
field turned over or across is slid off rather than stood on. A kit body takes
the field as a vector: the component along its up drives the vertical channel,
and an airborne body keeps the rest as a ballistic tangent that the drive does
not shape and a turn of the up does not move (`ApplyHoldGravity`, `SetUp`).

A grounded walker projects velocity onto its support and follows downward surfaces
within `motion.groundSnap` (0.3 m by default, scaled with the body). Jump and
launch operations release support. `FixedStepUp.TrySnap` supplies the same landing
as step-up: one support-distance query and one landing sweep; there is no inward-speed
bias.

A grounded walker steps up a riser no taller than its kit's
`WorldMotion.StepHeight` (`stepHeight`, scaled with the body, zero by
default). `ResolveProgramContacts` runs the ordinary sweep through a
`BodyContactStep` bound to the body's pose and volumes; when the body was
grounded last tick, the sweep reported a non-walkable push, the program owns
the vertical contact channel and no pull hold owns it, `Puck.Physics`'
`FixedStepUp` retries the step through that same sweep, so an entity-aware
field resolves the retry against the other bodies too. The retry replaces the
blocked step only when it lands grounded on a walkable surface, so a face
steeper than `maxSlopeDegrees` is never stepped onto. A lateral approach to a
box edge/fillet or cylinder rim is an obstruction even when its closest-feature
normal tilts into the walkable cone, provided the surface witness stands above
the pre-move foot. Its `RequiredStepHeight` measures the local edge clearance,
including a rounded box's full fillet radius; a tilted ramp's distant apex
never gates its low end. A shorter step cannot climb a kerb by repeated
partial landings. Falling or resting at the same edge retains its surface
normal and rounded support. `body.motion` echoes
the body's effective `stepHeight=`, and `world.kits` the kit's.

A body grounded on a scaling solid rides it with either contact provider;
an attached solid's carrier pose is admitted by the analytic provider.
`WorldColliderSet` keeps the previous refresh's colliders and each moving row's
resolved origin, rotation and scale at its last two refreshes; right after `RefreshAttached`,
`WorldPopulation.AdvanceSimulated` asks it, for every active grounded
locomotion body (seats included, rigid and carried bodies excluded), whether
the previous geometry supplies a walkable narrowphase contact. The carrier's
translation, yaw and scale move the rider's foot point before its own step. This works
for yawed boxes and cylinders as well as axis-aligned boxes. The rider's attitude
remains owned by its motion program. `AttachedPlatformRideLawTests` covers rise
and descent on both axis-aligned and yawed support.

`WorldTick` supplies the current authority definition to the population step.
The scale sample reads that definition's live arena, including after checkpoint
restoration replaces it; the definition retained by compiled geometry is not a
live state source. The checkpoint restores the captured sample without consuming
the following tick's carrier displacement. `SolidSizeLawTests` covers boot and
warm restoration with both contact providers.

A kit shaping its planar velocity through a `dynamics` row (rather than a
whole-vector `along` row) carries the follower's Q32 state—position
and velocity raws, plus the previous commanded target the `r` term needs—
as ordinary `WorldBody` sim state (`WorldBody.Dynamics.cs`); a medium hold's
vertical lane carries the scalar counterpart. Cross-world motion continuity
round-trips their values through `WorldBodyTransferState`. A same-world authority
checkpoint additionally carries their seeded latches, the arbitrary-up
frame/reseat/turn fractions, and complete hold/tether state in the body's sections
(`WorldBodySections`, written by `WorldAuthorityCheckpointCodec`; still under development:
an incompatible wire or restored-authority contract moves `SupportedVersion`,
and older versions have no compatibility reader).

`kit.autonomy` independently batches non-human motion and producer steering in
engine-tick time. Bodies are deterministically phased across each interval;
elapsed time is integrated in one batch. A refresh lands on the first authority
tick at or past each slot of the body's cadence grid (`CadenceDue` in
`WorldPopulation.Step.cs`), so a cadence that is no whole number of authority
ticks keeps its authored rate on average, and a refresh covers whatever whole
number of engine ticks it batched: the roam oscillators integrate it through
rate accumulators whose remainders ride the producer checkpoint section, and a
per-step share (a hold's pull reach) is `FixedTickConversion.ShareOfStep`.
Local seats, connected remote humans,
live sources, tapes, and bodies with pending external input stay at full
authority rate. `motionSeconds` must remain zero on `bodyContact: solid`, since
a body skipped for a tick cannot honestly participate in that tick's dynamic
contact solve. Use overlap bodies for large flocks and tune perception,
steering, and motion cadences independently.

`collision.events` bounds proximity-event work separately from physical
contact: established pairs have continuity priority, new discovery uses a
deterministic sweep with per-body candidate and degree limits plus a global
begin budget. `maxPairsPerBody: 0` disables pair events without disabling
world contact. Saturation deliberately omits lower-priority new event pairs.

`collision.bodyContacts` is the separate physical-depenetration budget for two
`solid` kits. Its per-body box-overlapping candidate budget (default 32, maximum 256) and
resolved-pair degree (default 8, maximum 16) bound a fully coincident crowd;
stable population order decides which later pairs are omitted.

Body contacts, collision-event discovery and the retained index of sleeping
bodies are one broadphase, `Puck.Physics.FixedSweepGrid`: an X sweep over
bounding spheres sorted by least X then population index, crossed with a
fixed-point Y/Z grid whose cells span the largest sphere's diameter, so only
the same or adjacent cells can overlap. A pair search merges the nine
neighbouring cells' lists in sweep order and culls on all three axes before it
charges a candidate, so an X-aligned crowd spread along Y or Z spends no budget
on bodies it cannot touch, and events and contacts see the same candidates. A
box query (a sleeper near an awake body, or near a contact-field change) visits
only the cells its box covers. Reused population-sized storage keeps the
broadphase allocation-free after load.
The counters `DynamicContactPairVisits` (before Y/Z rejection or candidate limits),
`DynamicContactCandidates`, `DynamicContactNarrowPairs`,
`DynamicContactResolvedPairs`, and `DynamicContactLimitedBodies` expose the
actual work to tests and host diagnostics.

### Rigid dynamics (`WorldBody.Rigid.cs`, `WorldPopulation.Rigid.cs`)

A kit carrying a `rigid` facet (`FixedWorldRigid`, derived from the kit's own
sphere/capsule/box/ellipsoid collider and authored mass via `Puck.Maths.FixedMassProperties`)
hands its bodies to the population's one rigid solve instead of the grounded/free
motion program. `WorldBody.Advance` only prepares the step (`PrepareRigidStep`):
it records the start a refused sweep restores, damps both velocities by their
authored per-second rates, takes the solved gravity as the step's acceleration,
and runs one implicit gyroscopic step (`Puck.Physics.FixedGyroscopicStep`), which then
rescales the spin its Newton solve dissipated as far as neither the momentum magnitude nor the energy before the
step is exceeded (`physics.bodies.gyroscopic-rescale-skips` counts the steps that could not). Once
every body has advanced, `ResolveDynamicContacts` runs one broadphase and one
narrowphase query per pair and `WorldPopulation.SolveRigidContacts` solves every
awake rigid body together through `Puck.Physics.FixedRigidWorld`
(`collision.bodyContacts.rigidSubstepCeiling` substeps a tick):

- **Surface contacts.** Each body's contact generation (`ProbeRigidSurface`)
  asks the contact field for every static surface within the step's travel plus
  the contact reach, one exact query per collider at the start pose
  (`IContactField.CollectContacts`, `FixedStaticContactSolver.CollectContacts`);
  coplanar surfaces merge into the deepest and the deepest three are kept. A
  body that can travel farther than the contact reach this step, or a field that
  cannot answer per surface (a signed-distance field, a field collider within
  reach, a body standing in a portal's opening, an adjacency merge), is probed by
  one certified sweep of the predicted motion instead, whose
  walkable and non-walkable normals become the surfaces; that sweep's refusal
  blocks the body for the tick. `Puck.Physics.FixedRigidContacts` spreads each
  surface over the body's support features with their own separations.
- **Body contacts.** A broadphase pair with a rigid side, within what both
  bodies can travel this step plus the rest band (`WorldBody.ContactTravel`,
  `WorldPopulation.RigidRestBand`), wakes its sleepers and becomes a manifold of
  its own, so the step meets the contact speculatively before the pair overlaps:
  two boxes contribute the upper face's corners clamped onto the lower box, a
  curved body its support point. A kit body is a
  static side carrying its live velocity (`WorldBody.TwoBodyHandle`), so it pushes
  a rigid body and is never pushed by one. Two kit bodies still share their
  overlap positionally.
- **Ownership.** Every manifold is owned by one body and carried in its
  continuation: a body's surface contact, its contacts with kit bodies, and its
  contacts with rigid bodies of higher index (`WorldBody.RigidContacts`). A body
  owns at most `maxPairsPerBody` body contacts plus its surface contact, the
  degree the broadphase admits, so no admitted contact is dropped for room. A
  manifold the step produced no candidates for is released.
- **Commit.** Each body rotates and translates about its centre of mass by the
  solve's displacement. A body whose solved root departs from the predicted root
  by more than `rigidSubstepTravelFraction` of its bounding radius (floored by
  `rigidSubstepMinimumTravel`) is re-certified by a guard sweep from its start,
  whose refusal blocks it. Rigid integration publishes `Grounded` and the contact
  count from contacts under the walkable slope that carried load.
- **Rest and rolling.** A contact settles at the solver's rest offset
  (`FixedRigidSolverOptions.RestOffset`): within the rest band it is a plain
  non-penetration constraint, so a resting body neither sinks under its load nor
  reads as penetrating its support's skin. Each contact point resists the pair's
  relative rolling with an angular impulse of at most `rollingResistance` times
  its normal impulse, solved beside friction. A torsional row about the contact
  normal uses that same authored lever as its patch radius and the same load
  bound, so a curved body spun on one point also settles.
- **Partitions.** The probes (with each body's surface manifold) and the
  commits (with each body's finish) run in fixed partitions of 32 consecutive
  entity indices (`WorldPopulation.RigidPartitionSlots`), forked as `Tick` jobs
  across the step's `JobPool`; each partition owns its surfaces, candidates,
  manifolds, step log and the `ScratchContext` its bodies' contact queries
  borrow from (`WorldBody.BindScratch`), and the join opens their contacts and
  replays their logs in roster order (`WorldPopulation.RigidPartitions.cs`). The
  `FixedRigidWorld` solve runs island by island (`FixedRigidIslands`), the
  islands forked the same way: an island is the bodies a chain of manifolds
  through dynamic bodies joins (a static side, the floor or a kit body, joins
  nothing), numbered by its lowest roster body, with its bodies in roster order
  and its manifolds in the one sweep's order filtered to it, so each body and
  manifold ends bit-identical to one sweep over all of them. A pile is one
  island. The body pairs' manifolds, the solve's opening and close and the
  contact store stay serial. `world.counters physics.bodies` counts the
  partitions and islands run (`rigid-partitions`, `rigid-islands`), the phases
  and solves forked and the bodies they held (`rigid-forks`,
  `rigid-forked-bodies`, `rigid-island-forks`, `rigid-island-forked-bodies`),
  those run on the stepping thread (`rigid-serial`, `rigid-island-serial`), the
  solves that could not split (`rigid-island-whole`) and the largest island
  (`rigid-island-peak`); `world.tick` counts the boundary scan's the same way
  (`scan-partitions`, `scan-forks`, `scan-forked-seats`, `scan-serial`).

`WorldBody.ScaleRigid` derives a scale-consistent copy of the compiled facet
from the body's own live `Scale` (`WorldBody.Scale.cs`) on every read:
mass ∝ `Scale`³ against the authored mass at scale 1, inertia (mass·length²)
∝ `Scale`⁵ so inverse mass/inertia scale by `Scale`⁻³/`Scale`⁻⁵, and the
centre-of-mass offset, bounding radius and rolling-resistance lever ∝
`Scale`—the same linear rule `ScaledColliderVolumes` applies to the collider
itself. Restitution, friction and both damping rates are dimensionless or
per-second coefficients, unaffected by `Scale`. `RigidCenterOfMass` (`body.where`'s
`com=`) is `root + orientation·(CenterOffset × Scale)`. Restitution below
`collision.bodyContacts.rigidPairRestitutionSpeed` is zero, so bodies at rest
never micro-bounce. A carried body is posed by its carrier and enters the solve
as a static side with that carrier's velocity; a rigid body it overlaps receives
the contact impulse through the same solver as every other rigid contact.

A body settles to `Puck.Physics.Motion.ActionFact.Resting` (`BodyFacts.Resting`,
published by `WorldBody.FactHolds`) after its fastest point (linear speed plus
angular speed times its bounding radius) stays below the scaled rest speed for
the authored hold window while supported; the latch zeroes both velocities.
Once every member of a contact island rests, the population parks the island:
its members leave the step until something wakes it (`TryApplyRigidImpulse`, a
broadphase overlap with an awake body, `Pose`, `Glide`, `Reconcile`, a changed
scale or collider/rigid facet, `SetContactField` handing it a different field,
or a moved kit-body support). Parking reads the island from the bodies' own
persistent contacts (an occupied rigid contact joins two bodies; a contact with
a kit body is a support), then records it: each body is Awake or Parked(root)
(`WorldBody.RigidSleepRootPlusOne`), indexed by root, and a wake reads that
record and every contact the woken body owns or another owns with it, never
slot occupancy (`WorldPopulation.Sleep.cs`). A discontinuity (a teleport, a
collider or rigid-facet change, or a slot releasing its body) passes one door,
`WorldPopulation.DisturbBody`, before it lands: it wakes the body's island and
every parked island the body touches, then forgets the body's contacts on both
sides, so whatever rests on a posed, recompiled or removed body wakes. One
owner rule (`WorldRigidContacts.Owner`) decides which body holds a pair's
manifold for contact generation, support and checkpoint validation. An awake
body's nearby sleepers are found with its travel-grown sweep radius, the bound
the pair test itself applies. This is what makes
`$physics:quiescent`/the `resting` fact mean a body is not moving. `body.impulse`
(`WorldCommand.RigidImpulse`, checked for `IsRigid` server-side and refused
by name otherwise, then `WorldBody.TryApplyRigidImpulse`—refused by name a
second way when the impulse's scaled velocity delta overflows the fixed-point
representation, leaving velocity entirely unchanged) wakes it.
`$physics:quiescent` (`WorldPopulation.RigidBodiesQuiescent`) reads 1 when every
active rigid body rests uncarried, vacuously 1 for a world authoring none. The
scoped expression `physics(quiescent, roster)` checks only the count-1
inhabitants named by a keyed row's authored keys
(`WorldPopulation.RigidPlacementsQuiescent`). Sleeping bodies retain a spatial
index of frozen bounds (a `FixedSweepGrid`): only an awake body's nearby sleepers
enter the broadphase, and a bounded contact-field change takes its candidates
from the same index over the change box, so a change that reaches no sleeper
visits none; the parked bodies observe the field together through the
population's own observation. A changed solved gravity vector wakes affected
islands before integration. `world.rigid` echoes the live per-body census plus
the quiescent verdict; `world.budget`'s `rigid` segment echoes the last step's
solved bodies, manifolds, contact points, guard sweeps and solver refusals and
the compiled policy. The checkpoint entry carries each body's owned contact
slots (`BodyContactsSection`: partner, slot, identity,
anchors, normal, normal and friction impulses, idle count), so the continuation
hash, the checkpoint and a scoped replay all carry the warm start. A surface
slot names a static collider by an identity that is a function of the document
alone (`IContactField.SurfaceIdentity`: the row that compiles the collider and
its ordinal among that row's colliders, `WorldColliderSet`), never by its index
in the set, so a rebuild that changes one row's colliders (a door swap) leaves
every other surface slot's warm start standing; the
diagnostic population hash (`WorldReplaySnapshot.HashState`) covers linear and
angular velocity, the resting latch and hold-tick counter and canonical
sleeping-island membership. A kit swap that
adds or drops the `rigid` facet resets every rigid-solver field
(`WorldBody.RecompileKit`) rather than leaking the other kind of body's stale
state forward; a live retune that keeps the facet carries its velocity
through unchanged. Cross-world transfer of a rigid body is refused by name
(`WorldInstanceHost.Transfers.cs`); a carrier holding one refuses its OWN
transfer for the same reason (see Carry below).

`TryApplyRigidImpulse` refuses by name a second way beyond a raw fixed-point
overflow: the resulting velocity's magnitude may not exceed
`WorldPopulation.RigidVelocityCeiling`—the document's own declared speed
ceiling (`WorldFacePortalPolicy.SpeedCeiling`, the fastest travel the
document declares), so a degenerate `body.impulse` magnitude is
refused before it can reach the solver as an unrepresentable per-tick
position delta rather than accepted and left to overflow deeper in the
sweep. `world.budget`'s `rigid` segment echoes the compiled ceiling as
`impulseVelocityCeiling=`.

`WorldBody.ScaleRigid`'s inverse-mass/inverse-inertia scaling saturates to a
representable ceiling rather than reverting to the unscaled component when
the correctly rounded `Scale⁻³`/`Scale⁻⁵` product overflows the signed
64-bit raw—inverse inertia's fifth-power law reaches
`FixedRigidScales.RoomScale`'s placement well before inverse mass's
third-power one does, and reverting only the overflowing component would
leave it at the FULL-SIZE body's magnitude while every sibling component
already reflects the shrunk one, an inconsistency severe enough to read as
a light body friction can decelerate but that resists spinning as if it
were still heavy. Saturating both components the same way keeps every
scaled quantity moving in the SAME direction (lighter, easier to spin) past
the point the exact magnitude stops fitting.

### Carry, as attachment (`WorldBody.Carry.cs`, `WorldPopulation.Carry.cs`)

A kit's `carry` facet (`FixedWorldCarry`: a body-local frame offset, a
carry-mass ceiling, and a reach) is a
distinct facet from `rigid`—the seam `body.carry <carrier> <target>` and
`body.release [carrier]` use. `WorldBody.TryBeginCarry` refuses by name: a
carrier kit with no `carry` facet, a target with no collider, either
body already a party to another carry relationship, a target outside the
carrier's own live-scaled reach (`MaxReach × Scale`), or a target whose own
live-scaled `CarriedMass` (a rigid body's `RigidMass`, a walker's kit's
`inertialMass` × `Scale³`) exceeds the carrier's live-scaled ceiling
(its kit's own mass × `MaxCarryFraction` × `Scale³`—the same mass ∝ `Scale`³ law
`ScaleRigid` derives against). The relationship is a rule fact
(`carry(each, carrying|carriedBy)`) and an action fact (`Carrying`, `Carried`),
and a rigid body thrown from a carry past its flight speed flies with its
carrier as its thrower (`WorldBody.LaunchFlight`). The body-local carry offset scales linearly
with the carrier too, matching its collider and reach. A carried body's own `Advance` is a no-op—
its rigid integration is suspended, never solved—and
`WorldPopulation.PrepareCarriedBodies` first releases invalidated relationships
before integration; `UpdateCarriedBodies` runs after both advance passes and
tether correction, before body contacts, and again after the solve to follow a
rigid carrier's solved pose. It derives a desired position
and orientation from the carrier's final authoritative pose for that tick:
`carrier.root + carrier.orientation·(Offset × Scale)`. That desired position is
never taken unconditionally—TANGIBLE carry: the target's own collider is
swept from its previous position to the desired one against static geometry
(`WorldBody.FollowCarrier`, the same `IContactField.ResolveSweep` a rigid
body's own static contact uses), and `WorldPopulation.ResolveCarriedBodyPush`
then resolves the swept position against locomotion neighbours on the same
positional-split terms as a plain pair. Static-geometry and locomotion blocks
reach the carrier through `WorldBody.ApplyCarryBlock`, which uses the admitted
contact-response seam for a rigid carrier and the dynamic-contact seam for a
locomotion carrier. Both wake the carrier when moved. Against a free rigid body,
the carried collider enters `ResolveDynamicContacts`' broadphase and the one
rigid solve instead: `WorldBody.TwoBodyHandle` makes it static, with the carrier's
live velocity, so it pushes without being pushed. Its own carrier is excluded.
Manifolds owned by a carried lower-index body join the solve without putting
that body in the integration roster; old dynamic contacts are released on pickup.
A carried body stays outside `$physics:quiescent`'s census.
`body.release` refuses by name (`WorldPopulation.TryEndCarry`, leaving the
relationship untouched) when the target's CURRENT pose still overlaps static
geometry (`WorldBody.IsPenetratingStaticGeometry`—a zero-displacement probe
sweep) or another active body; otherwise it
hands the target back to the solver with the carrier's own current
velocity rather than snapping it to rest. `Carrying`/`CarriedBy` are `int?`
population indices (`-1` raw, on the same "never a boolean fact" terms
`AffectingSubject` already carries) folded into checkpoint
(`BodyMotionSection`) and the authoritative hash; a relationship whose
mirror breaks (a body going inactive, or a live kit retune away from the
facet either side depends on) self-heals in the same per-tick pass rather
than leaking a dangling reference forward. That pass walks a sorted,
preallocated table of active relationships, not the full population capacity.
`body.where` echoes
`carrying=<index>`/`carriedBy=<index>` only while set.

### Tether (`WorldBody.Tether.cs`)

A kit's `tether` facet (`FixedWorldTether?`, constructor/`RecompileKit`
parameter alongside `rigid`/`carry`) is a further distinct facet—the seam
`body.attach`/`body.detach`/`body.reel` use. `ProcessTetherIntent` reads the
facet's `attachChannel`/`detachChannel` ordinals DIRECTLY off the intent every
tick (never through the kit's action table, since it carries its own
threshold), firing at most one transition per tick: a detach edge always wins
over a same-tick attach edge, and a fresh attach only ever starts while
untethered. `TryAttachTether` throws a directed aim query
(`IContactField.TryNearestSurfaceAlongDirection`, over `FixedSurfaceQuery.TryNearestDirected`) along the body's facing
within `maxAnchorDistance`/`aimHalfAngle`; a candidate anchors a
`FixedTetherConstraint` at the candidate's own resolved distance (never the
authored ceiling), with `minLength` clamped down when authored past what the
attach actually found. `ProcessTetherReel` hands the held reel channel's
value straight to `ReelTether` at `lengthRate`, scaled by the channel's own
sign. `DetachTether` clears the tether and scales the body's surviving
planar/vertical velocity by `releaseVelocityScale`. `m_tether is not null` is
the single source of truth for "is this body attached"—there is no
separate mode field. An optional `modeState` counter ordinal, resolved once
at kit compile time, is written `1`/`0` on every transition
(`WriteTetherModeState`) so a world's camera program can `select` on it. A
kit swap that changes the facet's own presence (`RecompileKit`) drops any
live attach rather than let it dangle against ordinals the new (or absent)
facet no longer resolves, on the same terms a rigid-facet swap resets
solver-owned fields. Any other tether-facet retune drops a live attach and
publishes the cleared fact through its retained `modeState`. A changed attach/detach binding resets its old edge
history, and a changed `modeState` ordinal clears the old row and publishes
the live attach fact through the new one. A checkpoint's `BodyMotionSection`
carries the attach/detach previous-bits and the complete rope state
(length, min length, reel remainder, anchor) through
`WorldAuthorityCheckpointCodec` and the authoritative hash; a cross-world
transfer deliberately drops it (`WorldBodyTransferState` carries none of it) since a
tether anchor names the source authority's own coordinate frame.
`body.tether` echoes `attached=<yes|no> anchor=(x, y, z) rope=<length|n/a>`;
`body.where` trails `tether=<length> anchor=(x, y, z)` only while attached.
`WorldPopulation.ResolveTethers` (unchanged by the per-kit fold) solves every
attached body's rope after every body has integrated and dynamic contacts
have resolved, reading a body-anchored tether's anchor from the SAME tick's
just-advanced pose.

World rules can carry [decision policies](../Puck.World.Schema/README.md#decision-policies).
`WorldRuleHost.Decisions.cs` owns each binding's selected option, local PCG state,
reconsideration and commitment timers, and interrupt-edge memory. It reuses
ordinary predicate/expression/effect evaluation and keeps state through an
unchanged-policy recompile. The server checkpoint includes these bindings;
restore validates them before changing authority state, and authoritative
hashing visits their sorted keys without allocating a sorting buffer.
`world.decisions` reads the choices back, including the raw last-evaluated score
and consumed draw count. A policy edit starts a new decision episode rather
than applying old option ordinals to a different policy.
Parameterized neighbor options also retain the selected body's generation.
`WorldRuleHost.DecisionNeighbors.cs` freezes poses once before ordinary rules,
shares lazily rebuilt power-of-two range grids, and uses the physics sampler's
inspection bound even in a coincident crowd. Per-option reusable choice buffers
avoid a population-sized stack or per-reconsideration allocation. The selected
individual's gate is checked during commitment; physical perception refreshes
only when deliberation runs. Diagnostic work counters are not simulation state.
`world.budget` reports the shared pose-image and range-grid ceilings alongside
query work, including how many grid points may be sorted in one tick. The
static ceiling does not discount authored cadence because all policies can
reconsider together. It is a structural work sheet, not a frame-time prediction.

Committed journal entries use `WorldSubmissionCodec.TryEncodeCommittedMutation`
and `TryDecodeCommittedMutation`: world-authored rule effects must survive a
checkpoint. Pending external submissions and replayed external inputs retain
the live mutation codec, which refuses a world actor on both encode and decode.
The committed codec admits only the canonical world actor and does not relax
nested grant validation.

### Transfer recovery and forwarding

With a crossing log installed (`WorldServer.InstallCrossingLog`,
`WorldServer.Crossings.cs`), every crossing step a peer can see is written ahead
(`WorldCrossingRecord.cs`): the source's allocation of a transfer id before its
first reservation under it, the destination's lease before it accepts, the
source's departure before its commit, the destination's arrival before its
answer (`WorldTransferEscrow`), the destination's tombstone before its first
`Missing` for a key, and the source's settlement before its acknowledgement or
its return (`WorldInstanceHost.CrossingLog.cs`).
A record that does not land refuses its step. A log that answers later leaves
the record in flight (`WorldCrossingStep`): the authority sends no other record
and captures no checkpoint until it settles at a tick boundary, and the step
that wrote it waits until then. A host step parks (a transfer on its
`ParkedAllocation`, an in-doubt transfer on its `Departure` or `Settlement`); a
reservation, commit or hop grant is decided again when the record settles
(`WorldServer.DecideCrossingAsync`). `RecoverCrossings` redoes the
records a restored checkpoint does not reflect — the escrow's crossing sequence
is the watermark — and the drain reconciles the rest. A silo row's log is its
authority journal (`Puck.World.Silo`'s `WorldSiloHost.Crossings.cs`).

The escrow's key ledger (`WorldTransferEscrow.Keys.cs`) gives every key that
holds anything here one row (a live lease, a retained commit, an uncertain
arrival, or a settled key, committed or dead), so a key is leased at most once
and `Missing` is final: a resent reservation or commit under a spent key is
refused, and a committed key answers `Committed` whatever payload arrives. A key
takes its row only through `RowRefusal`, checked before its lease or tombstone
is written; a record the log does not take changes nothing. Settled rows below
a source's settled floor (`WorldTransferReservationRequest.SourceFloor`) are
dropped; `WorldTransferLimits.TransferKeys` bounds the rows, and
`TransferKeysPerSource` each source's own share, refusing new work rather than
evicting a row ([worlds](../../docs/overview.md)).

An occupied source slot retains its pending recovery; a rollback-only checkpoint
keeps only the remaining paired body/profile records and can never retry Commit.
Restoration reinstalls the original mobility identity even if that slot was reused.
A reservation only reads the traveler's mobility credential
(`WorldPopulation.ReadMobility`); the departure's detach mints it
(`DetachForTransfer`), the one step a replay's re-drive also runs, so a refused,
retried or aborted reservation changes nothing the authoritative hash folds.
The reservation releases the authority gate for the peer call, so the detach
compares the reserved mobility, slot generation included, with the occupant's
inside the same gated operation: a peer that replaced the reserved traveler
refuses by name and is never detached, committed or restored under the
original traveler's credential.
A contradictory peer commit verdict after rollback leaves recovery held and
reports once; it cannot create another body or stop unrelated worlds.
Non-atomic parties split before reservation, so a parent lease cannot block its
own children. Each child has its own capacity verdict.

The mobility identity carries the traveler's way back
(`WorldMobilityIdentity.Origins`, a `WorldTravelOrigins`): the doors it came
through, each the authenticated source authority and the reservation's border.
Only the destination's landing changes it (`WorldTravelOrigins.Arrive`, in the
escrow's one landing, from the commit member's `CrossedDoor`), so the source
sends it as held and its detach comparison is unaffected. A door whose route
leads to `$origin` reads the record in the portal scan's resolution
(`TryResolveOrigin`): the last door's authority, else the first's, as a running
instance of this host or, failing that, at the endpoint this world's own
admission rows vouch for that authority (`WorldAdmissionEntry.ReachedAt`, the
`endpoint` of the `signsDirectly` pin or exact `federatedAuthority` row naming
it). The record carries no endpoint, so a forged one steers no host into
dialling anywhere. It is enqueued as a mapped transfer out of the recorded
face: to the existing instance, or to `TransferDestination.Remote` with no
document, which `TryOpenRemoteAuthority` dials as it dials a fixed remote
destination, held to the recorded namespace. With neither, the door's
`fallback` or a named refusal; a return refused for good takes the fallback
too (`ReturnRefusedPortalCrossing`). The reservation carries
`ReturnsToOrigin`, and the destination's escrow lands such a member, companions
included, only if it recorded that member's departure and the member comes back
at a later epoch than it left at (`WorldTransferEscrow.Departed`, from the
departure table `DetachForTransfer` writes and the escrow checkpoint carries),
so a forged record cannot deliver a traveller into a world that never sent it. A
mapped portal reservation also names its `Counterpart`; the destination
resolves the face against its own document, refuses one that names none, and
answers its frame (`CounterpartFrame`), which the source maps the travellers
onto. A recorded authority is a lifetime-qualified identity, so a world
stopped and started again is not the world a traveler left.

A queued transfer is bound to the instance lifetime that queued it
(`PendingTransfer.Source`) and to its members' mobility incarnations as queued;
the drain refuses by name one whose lifetime stopped or whose member slot now
holds another body or none, before any reservation. A name `TryStart` starts
again takes a lifetime-qualified authority identity, so incarnations never
repeat across lifetimes. Every transfer id is minted from the source lifetime's
counter, past every id its `WorldInstance.DrainedTransfers`
(`WorldDrainedTransferIds`) holds, and never reused. The drained set is not a
high-water mark: a party split, a followed pose and a capacity retry apply ids
out of enqueue order, and the watermark passes an id only once that id drained.
The host-row checkpoint's `AppliedTransferHighWater` is that watermark and
`AppliedTransferIds` the drained ids above it. An emptied instance a queued
transfer is bound for is reaped only after the drain that leaves nothing queued
for it (`QueuedTransferInterleavingLawTests`).

Component stress and replay MATCH alone do not prove
federated delivery; transport and host recovery require their own checks. The
host retains unresolved destination identities, remote endpoints, and exact commit
payloads through repeated capture and restore.
`RestoreRow` validates all in-doubt and forwarding records before changing host state. A local
destination can be admitted later: reconciliation matches its authority identity,
not merely its registry name. Reinstalling a host slice replaces its transaction
records without duplicating them. The original cohort and source boundary frame
also survive partial rollback and restart, so a confirmed refusal can still clamp
the traveler inside the source boundary. Resolver destination, scope, and generation
remain available for outcome narration.

A known destination commit is checkpointed as `CommitConfirmed` until every
source-side route and roster publication succeeds. A publication failure reports
`PUBLICATION-PENDING` once per running recovery record and retains its exact member
payloads and frozen source histories. Retries, including after restart, finish
publication without querying status, committing again, or restoring a second body
at the source. The captured `FollowedSeatMask` keeps an already-moved participant
occupied if a later member's publication fails. Only successful publication retires
source histories and acknowledges the destination's exact commit receipt. Restore
rejects contradictory commit/rollback phases and invalid or overlapping seat masks
before replacing host state.

Remote recovery reconnects through the networking library using the retained
endpoint and expected authority identity. After a confirmed commit, forwarding
and local seat routes derive their credential from the retained traveler and
its next ownership epoch, never from a connection's reservation cache. A fresh
connection did not perform the original reservation; a slot-keyed cache might
also name a later occupant.

Once a transfer is finished, the source keeps a forwarding route so input sent
to the old authority can still reach the traveler. These routes survive restarts
independently of pending transactions. Each captures the original source authority,
destination identity, and mobility credential; remote routes also capture their
endpoint and definition. A missing local destination produces a named unavailable
result and remains saved until that exact authority is admitted, even under a
different registry name. Remote routes reconnect lazily over QUIC and check the
expected authority identity. No connection or held-input lease is stored in the
checkpoint. Replacing a local route releases its old held-input lease, and that
retired lease cannot publish again. An empty source authority with forwarding
routes is not automatically reaped. Explicitly stopping a destination unbinds
incoming routes; admitting the same authority later binds them again. Stopping or
reaping an instance stops its server (`WorldServer.Stop`): admission closes, and
every submission still pending is answered at once with a refusal naming the stop
(`world.authority.stopped`), through the typed completion and the edit echo a
refusal at the tick boundary uses, as is every submission after it. A submission
forwarded to a committed traveler's destination answers through the same typed
completion (`WorldLocalForwardedAuthority.TryApplySubmission`,
`IWorldForwardedAuthority.TryForwardSubmission`): a buffered mutation's answer is
the verdict the destination's tick applied, which the peer host awaits before it
writes the completion back. On the traveler's side, `WorldFederatedServerLink`
submits a mutation that carries a completion without waiting: the call returns at
once, and the verdict, or the routed deadline's refusal
(`world.transport.completion-unavailable`, naming the deadline), reaches the
completion when the lane answers (`WorldRemoteAuthority.AnswerAsync`). Other
submissions still wait for their answer, bounded by the same deadline.

The route follows later transfers whether a hop is local or reached over QUIC.
Each hop checks its own source-scoped credential before following the next route.
Nothing forwarded enters a local hop from its caller's thread, which is another
row's tick thread draining that row's mailbox. A forwarded intent crosses the
hop's own mailbox and is published at that row's next tick boundary
(`WorldLocalForwardedAuthority.TryForwardIntent`), as a batch reaching a remote
hop is published at that authority's boundary; the row admits it at the tick
after the last one it completed, and a row whose tick is already prepared in the
same wave is never reached. A routed submission and a route question cross the
same mailbox (`TryForwardSubmission`, `DescribeRouteAsync`, posted through
`WorldServer.TryPostToTickThread` with what answers the caller should the row
freeze for retirement first): at the row's boundary its credential is read and
the act applied to the live body, or the row's own onward route followed, under
one hold of its gate, and the caller's completion (or the route question's task)
is answered there, or at the boundary of the authority the route leads to. A
buffered mutation's verdict still arrives at the tick boundary that applies it;
a submission no authority can answer is refused with
`world.transport.completion-unavailable`, as a remote hop's lane refuses one. A
traversal carries the hops it has taken across each mailbox and refuses after
64, so a broken route that forms a cycle is refused rather than followed for
good. An accepted leave retires the traveled credentials
and every retained branch for that incarnation in each forwarding host, without
removing another traveler's routes. The final body still follows the world's
authored reconnect-grace policy.

A local seat that follows a traveler to a remote destination follows it through
one route wrapper per seat (`WorldRemoteAuthority`), created at the seat's first
such crossing and reused by every later one. When `PublishCommittedTransfer`
creates the wrapper, it holds the commit's accumulated turn and publishes the
seat's claim through `WorldRemoteAuthority.PublishClaim`, which runs the
publication and then delivers the latest observed route, both under the wrapper's
route gate. An onward route observed before the claim reaches the seat once the
claim stands, and one observed while the claim is delivered waits on the gate, so
the seat takes each onward turn once and an older route never overtakes a newer
one. A claim published through a reused wrapper does not take the gate. The host
constructor's optional `travelerRouteStarted` callback is told of each newly
created wrapper before its claim is held and published, and every production
composition passes none. The federated-hosts harness in `tests/Puck.World.Presentation.Tests`
(`FederatedHosts`, `RoutedSeats`) passes it to observe an onward route before,
during and after the claim, across two hosts joined over QUIC.

The console can move any active body through that same transfer path:
`world.transfer <source-instance> body:<index> <target-instance>` uses a zero-based
body index, including creature and network-peer slots. Bare numbers select the
four local seats using their one-based display numbers; `party` selects the active
local-seat cohort. Explicit body targets do not bypass Drive grants or destination
admission, and an index outside the source world's actual capacity is refused at
the transfer drain.

A disconnected seat or peer does not drop its body on the spot—it PARKS
(`Entry.Parked`/`ParkedUntilTick`) for `bodies.reconnectGraceSeconds` (converted to ticks at compile),
retained pose/state and all, before `ReclaimExpiredParks` does what
`bodies.reconnect.expiry` says (remove it by default, or leave it standing,
or move it to an arrival); a matching re-Join takes it back as
`bodies.reconnect.resume` says (the retained body by default).
The park defers the BODY only: a disconnecting peer generation's grant rows are
released at the `PeerDisconnected` event itself (and a checkpoint restore
releases a restored park's at `RestoreCheckpoint`); a verified-identity
reconnect that resumes the parked body re-mints its admission templates, less
its runtime revocations, through the ordinary `PeerAdmitted` event.

## Network transport (`WorldPeerHost.cs`)

`WorldPeerHost` binds the networking library's QUIC peer listener where the host
allows it: `--listen` on a World, a row's `listen` in a silo document. A
document's `host.listen` is a request
([what a world folder may do](../../docs/reference/world-folder-trust.md)). Each
`WorldInstance.ListenEndpoint` is its activation's allowed endpoint, and
`ListenWithheld` says what was asked and not allowed. `WorldPeerNetwork` owns a shared, lazily created `Puck.Networking.Peers.Peer`.
The desktop persists its key under the state directory's `Network/peer.pk8`, or
uses the explicitly supplied federation key; a silo activation uses its configured
key. Local-only worlds initialize neither QUIC nor a certificate. There is no TCP
fallback. The library owns TLS, certificate-bound peer identity, message signatures,
and bounded message queues. `PeerStream` supplies ordered bytes to the World codecs,
segmenting large documents into bounded messages without changing their contents.
Before closing a completed World exchange, the host uses the networking library's
bounded stream drain (at most 500 ms on the host clock, cancelled by shutdown). A completed QUIC write
does not guarantee that immediate connection disposal preserves the final refusal;
the drain gives the reader time to consume it. An unadmitted connection retains
its handshake slot during this wait.

For the authenticated peer stream, this drain waits for the link to close, even
if the peer already ended its sending direction. A half-close after a truncated
identity frame must still leave the receiving direction open for its named refusal.

The host accepts an optional `TimeProvider` as its host clock: it runs the
handshake deadline, the refusal drain and the route-lookup retry pacing
(`RouteLookupRetryDelay`), supplies the instant an identity claim's validity
window is checked at, and runs the peer deadlines of a `WorldPeerNetwork` the host
owns. A supplied network's `Clock` is the host's clock, and a second clock beside
it is refused. Production uses `TimeProvider.System`. Tests pin the instant and
expire each deadline after observing the actual challenge, queued admission, or
drain, so neither claim validity nor timeout coverage depends on wall-clock time.
The one bound no clock governs is the QUIC/TLS transport handshake, which msquic
times itself; `transportHandshakeTimeout` sets it for a network the host owns, and
in-process tests pass a generous one. The storage-backed types
(`WorldAuthorityBlobStore`, `WorldHostedOrigin`, `WorldStorageNeighbourResolver`,
`WorldOwnedWorldSync`) and configured-extension observations likewise take the
host's clock for their per-call operation timeouts.
`WaitForPendingWorkAsync` completes when work is queued for the tick-thread drain,
so a loop that steps only when a connection has work waits on it instead of polling.

World admission remains an application policy, separate from proving possession
of a peer key. The networking handshake itself compares the two builds' wire identity (`WorldWire.Identity`, which
`WorldPeerNetwork` offers): a peer of another build is refused there, naming both identities, and the listener narrates
it on `world.listen`. After it, two World checks run off the tick thread before any body is
admitted—neither touches server state beyond a read-only document snapshot:
door 1 is the raw dialect handshake (`WorldProtocol.WireProtocolKey`
via `WorldHelloDoor.TryAccept`, `Puck.World.Protocol`); door 2, once door 1
passes, is the IDENTITY challenge-response
(`Puck.World.Protocol.WorldAdmissionDoor`)—the host mints a fresh
nonce, the peer answers with a signed `Puck.Attestation` claim (and, for a
vouching root, its two-hop chain) whose payload is the nonce bound to the
connection by `WorldAdmissionDoor.BindChallenge` (its client key is the
connector's own transport key hash, its server key the acceptor's, so a claim
elicited on one link cannot be replayed on another; the derivation is
`ChannelBinding.Bind`, shared with the federation proof), and the door verifies it against the world
document's own authored `admission` section, mapping the verified identity to
that entry's own authored grant templates. Each door refuses by its OWN named
spelling (`version-mismatch: …` vs `identity-refused: …`)—the two are never
conflated. Only once BOTH doors pass does population admission run
(`WorldServer.TryAdmitPeerConnection`, refused by name when the entity table
has no free slot or the document's `networkPlayers` admission cap, which counts remote
humans only, is already met); every
subsequent frame
(decoded through the SAME `WorldFrameCodec`/`WorldSubmissionCodec` leaves the
loopback and tape use), and disconnect
(`WorldServer.DisconnectPeerConnection`) are marshaled onto the tick thread—
`WorldServer`/`WorldPopulation`/`WorldGrants` carry no lock, so nothing may
touch them from a connection's background reader directly. The LOOPBACK path
(`WorldServer.ApplySession`'s `SessionRequest.Join` case, driven by
`LoopbackTransport`) crosses door 1 only, by construction—see that method's
own remarks on why the process boundary is the trust boundary there and no
identity check applies.
`WorldPeerHost.DrainPending`, called from `WorldServerStepShell.Step` before
`WorldServer.Step`, is where that hand-off actually applies: one global FIFO
for v1, no per-connection quotas or bounded-queue backpressure. A decoded
payload's own embedded principal (Command/Session/Mutation each carry one,
read directly by their handlers) is re-stamped with the connection's admitted
`Peer` identity before it becomes an envelope—a handler reads the identity
the door resolved, never the one the client's bytes claimed.

The socket reader verifies the proof and caches the earliest expiry across the signed
chain and the verifier's age limits. Readers and the idle timer refresh the verdict
when trust changes. The row mailbox checks the cached verdict before applying a request.
Closing a
session cancels its observation/intent streams and revokes peer grants through
the ordinary disconnect lifecycle. Any install that replaces the admission
policy (a `world.admission` mutation, an undo, a reload, a reset) re-authorizes
every connected peer in its own authority transition: `TryPrepareDocument`
folds into the transition the rows a peer no row admits any longer holds, and
the rows its prior admission minted that its current row does not
(`WorldGrants.PeerAdmissionRemovals`); `CommitInstall` then mints what the new
row grants (`WorldGrants.ReauthorizePeers`). A change to the federated-authority
rows also ends every session, since a session keeps no record of the row that
admitted it. Re-authorization disconnects transferred embodiments whose
admission entry disappeared; socket/control-session owners perform their own
single disconnect so delayed cleanup cannot revoke a resumed generation.
Authenticated federation connections have their
own `WorldPeerHost.MaximumFederationConnections` cap (256), independent of
unauthenticated handshakes and the population table, bounding socket cost and
synchronous observation fanout.

v1 is strictly request-then-response per connection, so no correlation id
travels on the wire; the downstream reply is a small NEW grammar
(`Puck.World.Protocol.WorldPeerWireFormat`) carrying exactly the Completion lane
(`WorldSubmissionResult`, i.e. Ack/Session/Query)—never a streamed
snapshot/definition/composition/lever (`WorldOutputHub`'s encoded lane stays
a scaffold beyond this one lane). `--connect` does not speak this door as a
client at all: `Puck.World.Program` enqueues a federation transfer
(`WorldInstanceHost.EnqueueTransfer` with `TransferDestination.Remote`),
which authenticates the resulting `WorldRemoteAuthority` purely over
`Puck.Networking.IAuthenticator` (`Puck.World.Protocol.WorldAttestedAuthenticator`,
a signed claim over the challenge—never a shared secret)—the interactive
attestation identity door above is server-side only today; no production
client crosses it.
`Puck.World.Console`'s `WorldNetworkCommandModule`'s `world.peers`, an operator verb, echoes the
connection table this class owns—each connection's verified admission
identity (domain/subject)—plus an `arrivals:` group naming every body
admitted by transfer and the authority its verdict was decided against;
`Puck.World`'s `WorldMutationCommandModule`'s
`world.admission` echoes the document's own authored `admission` entries—
the runtime and document halves of the admission decision, respectively.
`world.links`, in the same module, is the seam-liveness read-back: one line per
authored `adjacencies` row naming its destination, neighbour authority, the
tick-derived staleness/grace the `$link:` rule channel and the
`linkEstablished`/`linkDropped` event family both read, and—clearly marked
presentation-only, never a simulation input—the transport lane's wall-clock
backoff state.

Each connection's whole lifetime runs under `WorldNarrationScope.Current` set
to this row's `AuthorityIdentity` (an `AsyncLocal<string?>`, flows across every
await): a host running several rows uses it to tag the narration a connection
writes to `Console.Out`/`Console.Error` by which row wrote it, without
threading a row identity through every write site. Unset (and unread) on the
desktop.

## Engine narration (`WorldNarration.cs`, `WorldOutputHub.Narration.cs`)

A `WorldServer`/`WorldPeerHost`/`WorldRemoteAuthority`/`WorldReplayTape`/
`WorldInstanceHost`/`WorldOwnedWorlds`/`WorldMachineHost`
line that would otherwise write straight to `Console.Error` instead calls
`WorldOutputHub.Narrate(channel, format)`—`channel` is the bracketed tag the
line opens with (`world.grant`, `world.mutation`, `replay.drive`, …), `format`
a `Func<string>` invoked at most once and only while a sink is attached
(`HasNarrationSink`), so a quiet run pays for neither the interpolation nor
the write. `WorldServer.AttachNarrationSink`/`WorldInstanceHost.AttachNarrationSink`
attach an `IWorldNarrationSink`; `Puck.World.Console`'s `WorldConsoleNarrationSink`
is the one every composition root binds, so a headless script or canary reads
byte-identical lines to a direct `Console.Error` write—this project cannot
hold that implementation itself (`build/Architecture.props` denies it a
`System.Console` reference). A server's own
narration must be attached from its constructor's `narrationSink` parameter,
not after—the document's own authored grants narrate during construction,
before any post-build wiring step could reach them. The instance host takes its
sink the same way: the composition admits the boot row as it builds the host, and
that admission starts the worlds the row's screens show, so a refused start
narrates its reason before the container finishes. The machine host
(`WorldMachineHost` in [`Puck.World.Machines`](../Puck.World.Machines/README.md),
reached here through `IWorldMachineHost`) takes an optional `WorldOutputHub`/narration sink
because it owns no single server of its own to share (a peer singleton to
`WorldServer`, constructed first; `WorldOwnedWorlds`,
`WorldRemoteAuthority`, and `WorldFederatedServerLink` carry the same shape
for the identical reason). A narration site inside a loop that assigns any of
the format closure's captured locals before a possible early exit must gate
on `HasNarrationSink` first and re-bind what the line needs into locals scoped
to that one branch—the compiler hoists a captured loop-body variable into a
display class allocated at its own declaration, not at the closure literal, so
an unguarded capture allocates every iteration regardless of whether a sink is
attached (`WorldTick.Responses.cs`'s `SweepPlacementResponses` is the worked
example). No `Console.Error` write remains under this project:
`build/Architecture.props`'s `PuckArchitectureDeniedApi` lane for `System.Console`
is armed, and `PuckArchitectureDeniedApiGate` fails the build (PUCKARCH008) if the
compiled assembly references it.

### One admission entry, every ingress

`WorldGrants.TryAdmitVerifiedParticipant` is the only path from an ingress to a
population body plus grant rows. It takes a `WorldAdmissionVerdict` and nothing
else—no arm accepts raw `WorldGrant` rows—and only
`WorldAdmissionDoor` produces one: from a verified attestation claim
(`TryAdmit`), from an already-verified identity re-matched against a candidate
document (`TryMatchEntry`, the re-authorization an admission change runs), or
from an authenticated federation authority's namespace (`TryAdmitArrival`).
A caller with no verdict is refused by name rather than admitted on a default
seed. `WorldAdmissionGrant.MintFor` fills in the two fields a template
cannot carry—the grantee, and a `body:<n>` subject for a template
that authored none (`WorldAdmissionGrant.SubjectFor`)—and passes every other
field through, so an authored template states exactly what the peer or session
holds.

Only the operator writes the `admission` section: it is operator-only
(`WorldSectionFacts.IsOperatorOnly`, beside `grants` and the program sections),
and `WorldGrants.TryAdmitMutation` refuses every other principal's mutation of
it before it reads a grant, whatever the principal holds.

Verification returns its selected `TrustListEntry`; admission retains its mode
and complete pinned identity as `WorldAdmissionTrustIdentity`. Reauthorization
matches that identity, including the key, rather than trying other proof modes
with the same domain and subject. Peer events and checkpoints retain it.

A federated or colocated transfer crosses the same door. `WorldTransferEscrow`
runs `TryAdmitArrival` at reserve against the authenticated source authority.
Its verdict must grant `Drive` over each human body being reserved. The
destination remembers that verdict and the source's lease until commit.

For a network transfer each leased human also receives an individual
`WorldTransferMemberChallenge`. A reservation retry returns the same random
nonce for the same member, including after a checkpoint restore. The host can
supply `WorldRemoteAuthority.SeatCredentials` to sign the challenge for a
seat. The payload binds the nonce, source, transfer id and stable member id
to both authenticated transport fingerprints. At commit the destination
verifies each offered attestation through `WorldAdmissionDoor.TryAdmit` and
requires `Drive` over the reserved body. A failed proof refuses the commit.
The first traveller may use the source's admission without a personal proof.
Each later traveller without a proof requires a guest place on the federated
visitor row. Its `guests` count defaults to zero and can be at most three.

`WorldGrants.AdmitTransferredPeer` installs the selected verdict for each
traveller. The identity columns record the verified personal identity or the
authenticated authority, independently of the profile the traveller carries.
A destination's replay and crossing log keep the personal verdicts by member
id. Replaying the arrival uses these decisions without a credential or a
wall clock.

An `admission` row in `federatedAuthority` mode carries no key: its `domain` is
the authenticated authority namespace, or `*` for any authority that completes
the handshake. That namespace is `Puck.World.Protocol.WorldAttestedAuthenticator`'s own verified
claim subject—`host.authorityNamespace` when the document authors one, else the
boot instance identity (`Puck.World.WorldDefinitionLoader.BootInstanceName`)
—never a label the connecting peer merely asserted, so `*` is what a
document authors when it cannot know its neighbours' identities in advance.
Such a row is skipped
when the door builds its attestation trust list—it can never verify a claim—
and a document authoring arrivals alone still admits no connecting peer.
## Federation transport (`WorldFederationCodec.cs`)

`WorldWireLeaves` owns transfer keys and complete commit members shared by
federation, checkpoints and durable crossing records. The key reader refuses
a blank authority on every path. Replay carriers that pin rates separately
use its motion-only member leaf instead.

Portal forwarding and synthetic snapshot controllers build their semantic
source profiles through `WorldInputCatalog.SnapshotSources`. The producer and
authority install those sources through `WorldInputCatalog.CompileSources`,
which owns profile validation and neutral source initialization.

Outbound `WorldRemoteAuthority` construction requires the intended namespace.
Destination documents author `host.authorityNamespace` independently of the
`host.authority` endpoint; the peer must prove that namespace on every connection.
Public observation and prototype fetch require an explicit federated-authority
disclosure row. A public observation stream ends when that admission policy changes.

The same listener routes a second dialect off the first eight bytes:
`WorldFederationCodec.WireKey` (`PUCKFEDN`) opens an authority-to-authority connection
instead of a player connection. That connection is a persistent authenticated
lane—reciprocal challenge/proof once (`Puck.Networking.IAuthenticator`), then framed requests
in order, request-then-response, until `Observe` or `IntentStream` takes it
over and streams on it. The frame grammar, the bounded reader/writer, and the
refusal vocabulary are the shared ones in
`Puck.Networking/WireCodec.cs`, so this codec is not a second
wire dialect: every leaf is Try-shaped and bounded before it allocates, and
every refusal frame's text opens with a `WorldFederationRefusal` name.
`WorldPeerHost.FederationRefusals` counts those names, so a refusal is read back
by name rather than by sentence.

The federation handshake authenticates the destination before a client sends
operations. `Challenge` carries the server's fresh nonce. `Authenticate` carries
the client's fresh nonce and its proof; `Authenticated` carries the destination
namespace and its reciprocal proof. Both proofs bind the two nonces, the ordered
client and server transport-key fingerprints, and their direction. The server's
proof also binds the advertised namespace, which must equal its verified claim
subject. A copied proof cannot cross to another transport, another direction, or
another destination namespace. An expected namespace retained in recovery is
checked again after proof verification.

`WorldFederationCodec.BindProofChallenge` derives the authenticator's challenge
through `ChannelBinding.Bind` (HKDF-SHA256, preserving the nonce's length). The
input is the verifier's nonce; the transcript holds the protocol label, client
fingerprint and server fingerprint, then a context of the direction, destination
namespace (empty for the client proof) and the prover's nonce, encoded with the
bounded wire writer. Production nonces are
32 random bytes; each decoded nonce has a 256-byte ceiling, and both peers enforce
the authenticator's exact `ChallengeBytes` width before proving it.

A signed-in player's client (`WorldAttestedAuthenticator` with a
`remoteKeyHash`) authenticates its destination by that transport-key pin, which
replaces the reciprocal attestation proof for this client; every other client
verifies the destination's proof against its own trust rows. A server without a
signing oracle can admit a pinned client, but cannot authenticate itself to an
unpinned one.

An `Issue` request takes the authentication's place on a fresh federation
connection: the host's `WorldAttestationIssuer` checks the client key's
signature over `WorldFederationCodec.BindIssuanceChallenge` (the federation
challenge bound to both transport keys and the key being vouched for), then the
sign-in credential, and answers `Issued` with its two bindings or
`IssuanceRefused`. The connection authenticates nothing and closes.

Two ingress disciplines meet in this class, and which one applies is decided by
what the frame is:

- An ordinary admitted peer's admission, submissions, and disconnect, and
  every authenticated AUTHORITY operation—reserve, commit, abort, acknowledge,
  status, route, hop and custody questions, presence, forwarded submission,
  a traveler observation's open, close and refusal—run in the row mailbox:
  the socket worker awaits `RunOnTickThreadAsync`, and the work runs at the
  row's next tick boundary (`DrainPending`). No tick waits on a peer's answer
  (a crossing parks its step and resumes at a boundary), so two hosts
  crossing into one another never wait on each other's tick.
- Two paths still take the gate on their socket worker, inside
  `WorldServer.ExecuteAuthorityOperation`, serialized against the tick: a
  published intent batch, which a stall must not back up behind the tick
  rate (`StreamFederatedIntentsAsync`), and a prototype or content fetch,
  whose projection work stays off the tick thread
  (`WorldProjectionPrototypeFetch.FetchAsync`).

Whatever that gate protects is acquired and released under it.
`WorldOutputHub`'s subscriber list carries no lock of its own, so
`StreamProjectionAsync` attaches and disposes its projection lease in the row
mailbox, under the gate either way. Any check-then-act over
population state—is this transferred principal still live, then submit or
describe on its behalf—is ONE gated operation, never two.
`WorldServer.AuthorityGateContended` is invoked on a thread whose authority
operation finds the gate held elsewhere, just before it blocks; a law uses it
to hold a drain open until a racing operation has provably reached the gate.

The client half is `WorldRemoteAuthority` (`WorldRemoteAuthority.cs`), hosted in
this project though its type still carries the `Puck.World` namespace pending a
one-time normalization pass: an intent pump plus one
request lane per (source authority namespace, `WorldFederationLane` concern), so
connect, hello, and challenge are paid once per lane rather than once per
operation. A lane is strictly ordered, so transfer transactions and routed
traffic are kept on separate lanes rather than queueing behind each other. Only
a failure to connect takes a lane out of service; a break on an established
connection reconnects without entering backoff and re-sends only when
`ILaneProtocol.MayResend` says the kind is safe to send twice (`Submission`
never; the transfer-id-keyed kinds are idempotent at the host), otherwise the
request is answered `ConnectionClosed` and left in doubt. Each attempt runs
under a per-request deadline (`LaneRequestTimeout`): a peer that goes silent
after the request was written is answered `RequestTimedOut` with no re-send and
no backoff, and an unexpected exception from the dialect answers that one
request `LaneUnavailable` without killing the worker. A lane inside its backoff
window answers `LaneUnavailable` without touching a socket, which is what keeps
a closed edge from stalling the source's tick. A run that holds no federation
signing identity (no `--federation-key-file`) never opens a lane, an observer
session, or an intent stream at all: every request is answered
`LaneUnavailable` naming that, with one stderr line per authority, since no
connect could ever authenticate. An authenticator that verifies but cannot
prove (admission trust entries, no signing oracle) passes `IsConfigured`, so
the first proof it refuses is what reveals it; from then on the same gate
closes on it with the same answer.

`WorldRemoteAuthority` dials through its host's one `WorldPeerNetwork` — a routed
observer through its transaction authority's — and never builds a second; a
local-only instance, which holds no network, refuses federation by name. Every
bound it keeps runs on that network's `Clock`: the lane attempt
(`LaneRequestTimeout`), the connect retry (`ConnectRetryDelay`), the caller's
answer deadline (`RoutedRequestDeadline`), the observer and intent-stream
reconnect pacing, and the intent acknowledgement window. The tick-thread caller
still blocks for its answer, but on a `WaitAsync` deadline over that clock, never
a wall-clock `Task.Wait`.

Every document this codec writes goes out at the connection's disclosure tier.
`DisclosureFor` resolves it once per federation connection, through the same
`WorldAdmissionDoor.TryAdmitArrival` arm that decides what an arriving traveler
is minted; a namespace no `admission` row names gets `presentation`.
`EncodeDocument` writes `[tier byte][document bytes]`—a projection below
replica, the definition verbatim at replica—and `TryDecodeDocument` hydrates
the projection back into a `WorldDefinition` so the route answer, the
reservation reply, and the observation lane's `Definition` frame all keep their
existing shapes. Both arms hand back a document whose `state.<row>[.<key>]`
values are resolved, so a delivered definition is indistinguishable from a
file-loaded one and an arriving seat's binding recompose cannot fault on an
unresolved identifier; a projection leaf that still names a state cell is
refused as `PayloadMalformed`. A traveler's identity crosses as its
`WorldIdentityProjection` alone (id, name, color, rates, selected records,
facts), never its owned document: `WorldIdentityProjectionWire` is the one wire
form the reservation and commit leaves, the crossing log, the arrival tape and
the checkpoint all write, and a colocated crossing carries the same projection.
The destination lands `WorldIdentity.FromProjection`; a local seat coming home
rebinds to its owned identity, which adopts the carried facts and records
(`WorldOwnedWorlds.TryAdopt`) after every landing succeeds and the arrival is
durable, and `WorldOwnedWorlds.TrySave` refuses by name an identity its catalog
does not own. A catalog file refusal is named without interrupting the home
seat's binding or the arrival tap; the durable arrival retains the carried
projection for recovery. A save with no caller to refuse to, such as a console
write or a document submission, narrates its refusal on the catalog's hub. An
empty facts row preserves the owner's authored capacity.
Remote round trips do not adopt: the federation reservation leaf has no
admission field, so a decoded reservation is always a peer admission, since a
remote incarnation claim is unauthenticated. Offline replay uses a detached
catalog (`WorldOwnedWorlds.CreateReplayCopy`), and a re-driven home arrival
binds the projection its taped `WorldArrivalOutcome` records the live adoption
bound, through the escrow's replay binding (`WorldTransferEscrow.TryBindReplayed`,
which makes the bound identity project exactly that), and reports where the owned
identity has drifted from it since the recording
(`WorldReplaySnapshot.ReportAdoptionDrift`), so replay changes no live identity
or saved document and takes nothing from the live catalog. Checkpoint restore and source rollback
recovery rebind a home seat to its own restored catalog. Recovery applies a
departure newer than the checkpoint before live writes resume; an abort saves
the current identity, preserving writes made while its outcome was in doubt.
A retained transfer already in a checkpoint uses that checkpoint's catalog.
A visitor with a colliding id stays detached. One predicate,
`WorldServer.HomeSeatIdentity`, decides what a home seat is for all three: a
local seat whose incarnation, if it has crossed, this authority minted at that
seat, carrying the id of an identity its catalog owns.

An ordinary `Observe` stream attaches with the world's authored
`bodies.disclosure` and no observer body index. A narrowed policy
therefore cannot reveal embodied observations to that unembodied connection.
Its lane authenticated a source namespace, which names no body here, so its
documents are composed for the public observer.
Remote snapshots are sampled at that policy's `updateSeconds` cadence (0.03 s
by default; 0 requests every authority tick). The sampler coalesces skipped
field writes, accumulates the delivered `StepTicks`, and retains one-shot
teleport/correction hints. This sampling occurs only at QUIC projection egress;
the local client and authority simulation remain full-rate. For large remote
crowds, combine cadence with `radius` or `selfOnly` disclosure rather than
shipping every visible body unnecessarily.

The server queries the tick's spatial index when a sample is due. Each
reliable stream holds the body table in its last queued sample. The first
sample supplies a full table. Later samples name changed slots by ascending
gaps, marking departures separately. Generated field masks preserve the
exact words of the published pose and registers. Placement names are numbered
in visible slot order. One-shot continuity events travel separately and never
become a baseline. The reader checks a digest of the complete reconstructed
table and its events before delivery. A missed write forces a new generation
and primer before more changes can flow. Peers with the same projected entries
and baseline share body bytes. Inputs, cues, cell writes and stamps remain
specific to the recipient.

`WorldBodySample` embeds `EntitySnapshot` as a wire shape. The generator
requires a classification on each constructor parameter and uses declaration
order for the full record and delta mask. The two fields local to the sample
travel through the placement and event tables above. Retained samples copy
the borrowed register and attachment slices.

The test batch hashes the tick, entry count and reconstructed table digest.
The disclosure report prints the generated fields of the same records.
`WorldFederationSnapshotWireLawTests` discovers the public entity members
independently and changes each one alone. This checks what a digest shared
by both peers cannot detect, including a field omitted by both.

A creation or shade edit reaches a primed replica stream as a
`PresentationRows` record of the changed rows. Its stamp advances the stream
without replacing the held body table.
A body policy that moves with the edit owes a cut, and the stream primes
through its definition instead.
The `world.tick.interest-bodies`, `world.tick.interest-bytes` and
`world.tick.interest-candidates` counters measure body encoding and spatial
queries. `world.projection.samples-sent` counts completed sample writes.
`world.projection.stalled-samples` counts writes overtaken by later ticks,
and `world.projection.sample-age-ticks` sums how far they fell behind.

A transferred seat instead opens `ObserveTraveler` with its source-scoped mobility
credential. Its authenticated entry authority relays the current owner's
projection through the committed forwarding chain, including local worlds with
no network listener. At stream opening, every hop validates its own credential and
caps the requested document tier by its arrival policy; the request carries a
shared 64-hop limit. The final owner checks the traveler's Observe grant and
applies body-relative snapshot disclosure. A route seed precedes the definition
and snapshots. The stream's documents, and every `Route` answer, are composed
for the traveler's own peer principal through `WorldStateDisclosure.Disclose`
(`WorldFederationCodec.EncodeRoute` derives it from the route's entity), so a
traveler reads its own hidden rows and none of another's. Ownership, disclosed projection identity, or final Observe-grant changes invalidate
the stream, and the client reopens through its original authenticated entry rather
than dialing a private world name. Projection queues are bounded; a slow consumer
disconnects instead of blocking the simulation. Disposing the client lease cancels
observation, and consumer disconnect detaches the server subscription even when
the world is paused.

Each session or federation sink owns a `WorldDeliveryCursor` over a live
`WorldRecipientView`. The world's `WorldDisclosureImages` reads each row for an
audience through one writer, from the store and the audience's disclosure mask
alone, and shares a row's image between audiences whose masks are equal. A
steady tick takes only the row's digest and builds no image. A cursor holds
the image of each row it reads cell by cell, the keys of each row it reads
whole and a recipient sequence; reads cannot advance it.
Definitions seed the cursor, snapshots replace only changed observable images,
and resuming Observe uses the same path. Snapshot row headers carry hidden-count
and placeholder metadata. Key bits skip hidden value writes; structural changes
and the reverse index of zone and reader-list dependencies invalidate the rows
they affect. Traveller validity compares the projection last delivered, including
snapshot updates, rather than an authority install counter or object identity.
A disclosed definition's identity digests its frame (the document less its state
rows) beside each row's image and cell-free skeleton, so a tick that writes cells
refreshes only the rows it changed. The whole definition is composed again only for
a new source that no run of holdings moves and value installs reaches, a changed
policy index, or a withheld row its disclosed placements were dealt or answered
from; a source such a run reaches (door swaps and state writes, however many since
the audience was last asked) is adopted row by row (`WorldDisclosureImages.TryReadSourceRun`),
its placements digested over a tree of their rows' digests that each holdings move
carries forward, folding only the swapped rows' paths. The definition is assembled
as a document only for a delivery or a read. Whether a value-only delivery owes the
document (`WorldDeliveryCursor.FrameMoved`) reads only the images of those
placement-read rows, and a write that leaves a row's disclosed content as it was
keeps the image it had. `world.budget` reports shared image storage and per-tick work to the operator,
and `world.counters world.disclosure` its monotonic totals. Delivered definitions travel as root-member manifests (`WorldDocumentManifest`, validated by `WorldDefinitionValidator.TryValidateDelivered`), seat section continuations replicate as delta images over `WorldOwnBodyStream`/`WorldOwnBodyReceiver` (walking sections via `WorldPopulationEntryCheckpoint`), watchable machines stream deterministic input tapes (`WorldMachineRelay`, `WorldMachineTape`, `WorldMachineReplica`), and `WorldSessionRelay` currently relays self-world screens (cross-world and sky-layer relays remain open).

A remote-admitted body is tagged `WorldAdmissionFacts.RemoteHuman` on its entry
(`IsAdmittedPeer` reads it) so `world.population`'s census lever can never
silently reassign or deactivate a connected human's body—see "The entity
table" above.

## Persistence (`WorldPersistence*.cs`)

`WorldPersistence` is the last facade and owns no state of its own: journal
undo and its depth horizon, the authority checkpoint's capture and restore, the
simulation state hash, and the replay timeline gate. It walks the other facades
through its own private back-reference, which is exactly why it holds nothing.
`WorldServer.Persistence` reaches it, and `EnqueueUndo`, `FoldJournal`,
`FromCheckpoint`, `TryCaptureCheckpoint`, `RestoreCheckpoint` and
`TryApplyJournalTailMutation` stay on the server as forwarders.

A section whose state belongs to another facade reaches persistence through one
seam, `IWorldPersistedSection<TCheckpoint>` (append-hash, capture, restore),
which the owning facade implements explicitly: `WorldTick` for the
board-enforcement latch and `WorldRuleHost` for the decision runtime, the
latter through `IWorldPersistedDecisions`, which adds the checkpoint validation
only the decision policies can answer. Both the fold and the capture walk the
section in an order derived from its own entries, never from insertion order.

A checkpoint is durable and crosses machines (silo recovery, federation,
determinism attestation), so it names no machine-local path. An owned world's
asset directory is written relative to a root the restoring host supplies
(`WorldOwnedDocumentAnchor`): the owned-world catalog's directory, where a
loaded owned document lives, or the hosting world's document directory, where
a seeded one resolves its assets. The closer root wins. A capture refuses an
owned world whose directory lies under neither root; the codec refuses a
directory that is rooted or climbs out of its root; and a restore refuses by
name, before restoring anything, an owned world whose directory does not
resolve where it is restored. The journal base's origin (`WorldBaseOrigin`)
carries the rebuild's typed `WorldRebuildOrigin`, which its producer states and
nothing infers from a spelling. A base loaded from a `File` names that file
relative to the world's document directory, which the loader set to the file's
own, however the builder spelled the path; a restore resolves it against the
restoring world's directory or refuses by name. A base read from a hosted
world's `Store` names that store, which no machine keeps anywhere, so the
checkpoint writes it as it is and a restore never resolves it.
`CheckpointAssetAnchorLawTests` holds these rules.

Mounted guests use the mandatory `IWorldAddonHost` checkpoint boundary. Its strict
addon image is framed in `WorldAuthorityCheckpoint.Addons`, alongside machine
images, and captures supported guests even after they have run. A fresh server
retains this image until addon attachment and cannot step or capture meanwhile.
A live restore stages and validates all guest images before adopting authority
state, then commits the replacement at the same authority boundary. Recovery
retains pinned module sources with guest memory, independently of deployed files.
The codec enforces its section and whole-body decode bounds when encoding too.
The [addon runtime README](../Puck.World.Addons/README.md#durable-guest-state)
owns its complete state inventory and unsupported-resource refusals.

## The tick (`WorldTick*.cs`)

`WorldTick` is the tick facade of `WorldServer`: the one ordered domain and the
per-tick intent queue, the step clock, the co-driving contribution fold and its
`body.channels` read-back, and the per-tick engagement, transfer, field, music,
response, placement-deal, contribution-tenure and board-enforcement work, plus
the snapshot each completed tick emits. It reaches the server through its own
private back-reference; `WorldServer.Tick` reaches it, and `Step`, `Advance`,
`Submit`, `EnqueueIntent`, `ApplyIntentSubmission`, `ApplyServerEvent`,
`DrainAdministrative`, `DispatchServerEvent`, the transfer surface and the
`Describe*` read-backs stay on the server as forwarders.

An administrative drain that applies edits also emits a snapshot at the
unchanged completed tick. Replica sessions receive arena cell replacements
there while paused or stopped; they do not wait for simulation to resume.

## The document pipeline (`WorldDocument*.cs`)

`WorldDocument` is the document facade of `WorldServer`: the live
`WorldDefinition`, the journal base it is an edit history over, the buffered
live-edit ops, the mutation compose (`WorldDocument.Compose*.cs`) and apply
(`WorldDocument.Apply.cs`) pipeline, the generate arm, state-transform
admission, the solid field, and the per-tick delivery decision. It reaches the
server through its own private back-reference; `WorldServer.Document` reaches it, and
`Definition`, `JournalLength`, `SolidField`, `SolidRevision`, `Compact`,
`ApplyCommand`, `ApplyComposition`, `ApplyDesignation`, `ApplyScreenOp`,
`AttachAddons`, `AttachSink`, `EnqueueMutation`, `EnqueueRebuild`,
`ResolveRebuildNeighbours` and `TryApplyMutation` stay on the server as
forwarders. The arena build and install (`WorldServer.Arena.cs`) stay on the
server: every facade reads the same store.

## Principals and grants (`WorldGrants.cs`)

`WorldGrants` is the grants facade of `WorldServer`: the capability table
itself (`WorldGrants.cs`, `WorldGrants.RoleAuthority.cs`) plus the three halves
that run against it—the actor-checked grant/revoke doors and the mutation
admission rule (`WorldGrants.Application.cs`), the ownership escrow deadline
sweep (`WorldGrants.Ownership.cs`), and peer/session admission with its grant
minting (`WorldGrants.Admission.cs`). It reaches the server through its own
private back-reference; the server keeps `Grant`, `Revoke`, `GrantRows`,
`TryAdmitMutation`, `ApplySession`, `ApplySessionLever`,
`TryAdmitPeerConnection` and `DisconnectPeerConnection` as forwarders, and
`WorldServer.GrantTable` is the facade itself where `WorldServer.Grants`
remains the narrow `IWorldGrantsView`.

Every write submission carries its acting `Principal` (`Puck.Commands`)—a
seat, the console, a named addon guest, or a generation-bearing `Peer(index,
generation)`—and one server-side table,
`WorldGrants`, is the single place a write is authorized. A grant row is
`(grantee, capability, subject)`, where the `Grantee` is a principal, a group
or another document, plus optional exclusivity, an untrusted
principal's per-tick dispatch budget, and the co-driving reach/consent pair.
Capabilities are `Drive`, `Observe`, `Control`, `Mutate`, and `Edit`
("contribute to what is drawn" is `Mutate` over presentation-shaped
sections); subjects are the `all`
wildcard, `body:<n>`, `screen:<n>`, `section:<name>`,
`state:<name>`, `composition` (the shared window-composition authority),
`history` (the shared in-session history timeline, `Control` only),
`creation:<id>`/`placement:<id>` (one creations/placements row apiece,
`Mutate`-only), or the two world-events-feed subjects
`region:<name>`/`seat:<n>` (legitimate
only for `Observe`), with a positive per-capability legitimacy rule
(`WorldGrants.IsLegitimateSubject`) so a new subject shape is refused by
default. `state:<name>` is the one subject that
narrows BOTH mutation kind pairs over one named row—the whole-row
`UpsertStateRow`/`RemoveStateRow` AND the per-cell `UpsertStateCell`/
`RemoveStateCell` (a slot is a table with one key, so there is one row and
one subject, never a separate `table:<name>`)—beneath its
own section-level `Mutate` hold—`Edit` over the concrete row, checked a
SECOND time at apply—rather than replacing it.

**Two mask payloads, two types, never one lane with two readings.** A grant
row may carry a `MutationKindMask` (`WorldGrant.KindMask`, ordinals from
`WorldMutationKindCatalog`) on a `Mutate` row over `section:<name>`,
`creation:<id>`, or `placement:<id>`—the dispatch door—or on an
`Edit`/`state:<name>` row, where it
separates the per-cell writes from the whole-row re-authoring beneath one
subject (`verbs:UpsertStateCell,RemoveStateCell` grants "bump the score"
without "redefine the score"). It may instead carry a `DocumentWriteMask`
(`WorldGrant.WriteMask`, `WorldDocumentWriteKind`'s `Set`/`Add`) on a
`Mutate`/`state:<name>` row—the cross-document durable-state write-back
channel `WorldOwnedWorlds.Decide` gates. `WorldGrants.CarriesKindMask` /
`CarriesWriteMask` state which row shape carries which, positively and in
one place; a mask offered on any other shape is refused by name. The two are
distinct C# types because they were one `ulong` once, read under whichever
vocabulary the row's subject kind implied—bit 0 meaning `UpsertKit` on a
section row and `Set` on a state row. An ABSENT kind mask means FULL reach
(opt-in narrowing beneath an already deny-by-default capability); an ABSENT
write mask admits nothing (that channel's mask is what admits a foreign
write at all). Both echo BY NAME through `world.grants` and `world.why`, in
the same `verbs:`/`writes:` spelling that authors them, and a mask denial
names the verb it denied.

Local play seeds permissively at boot (seats and the console hold wide
grants; addon guests hold nothing until granted), and a world document can
additionally ship grant rows in its `grants` section, applied at boot through
the same path the live `world.grant` verb uses. Every enforcement point asks
the table before acting—the intent drain, command application, mutation
application, whole-document swaps and undo, engagement, profile edits, and
addon dispatch—and a denial is loud and data-shaped (a named
`[world.grant denied: …]` line; the write drops). The read-back verbs are
`world.grants`, `world.why`, and `body.channels`.

Peer authority is never pre-seeded by index. Each admission or census
reactivation bumps the slot's generation, scrubs stale-generation grants and
engagement routes through the revoke door, then mints the new generation's
default Control grant through the grant door. Admission and disconnect are
tape-covered server events, so offline replay uses those same doors.

For untrusted principals, authority travels as handles rather than names:
`WorldHandleTable.cs` projects a principal's grant rows into per-instance
slots (never a whole-domain designation), stamped with the minting principal
and capability, and generation-checked so a revoked or re-sorted handle
refuses on its next use with a distinct verdict. The architectural model and
its rulings are embedded directly in the code they govern; active design work is carried in
game design docs. This README is the reader-facing
summary; the CODE outranks it on any point of disagreement.

Two settled rulings worth restating here because their absence is invisible:
ownership latching is unified through this table (control applications'
occupancy included—do not invent a parallel ownership mechanism), and the
authority decision is deliberately not modeled as a lattice or quotient
(see the state document's "What is NOT algebra" entry).

A grant may also name a group as its grantee (`Grantee.Group`,
token `group:<id>`), held by every current member whose declared role
(`WorldGroupKind`'s role→capability map) reaches the granted capability. This
membership expansion (`WorldGrants.TryRoleGroupExpansion` over
`GroupRoleReach`, rule `GrantRule.GroupHold`) is read fresh from the live
role projection on every check, so a departed, null-role, or differently-roled
member never retains authority through a stale group hold. The projection is
derived from the document, not carried in a checkpoint: construction and every
install re-sync it through the admitted `WorldGrants.PreparedAuthorityTransition`, and checkpoint restoration
rebuilds it from the restored definition through that same transition before
any admission or read consults it, keeping the captured revision.

## Screen machines (`IWorldMachineHost.cs`)

Named `machines` declarations have independent ownership through the same host.
World construction, live machine-row edits, whole-document rebuilds, and undo
prepare candidate devices before installing them. Failed and abandoned plans
dispose their candidate resources and retain the live devices. Each replacement
gets a fresh generation; changing only `running` or bindings retains the device.
The `world.row` verbs edit these declarations and `machine.state` reports their
execution and binding outcomes.

Named memory bindings synchronize after rules and before machine advance. Reads
use one coherent provider inspection for the whole scalar, retain the last accepted
world value on failure, and expose availability through `MachineBindingState`.
Writes use the declared patch/bus semantics and checked/truncating conversion.
On-change memoization includes generation and binding configuration, so a replaced
device receives its first write even when the world value did not change. The memo
decides whether the next tick pokes or mirrors, so it is simulation state: a
checkpoint carries it ordered by machine and binding name, and every restore
replaces the live memo with it rather than merging. A restored world therefore
leaves alone a byte the machine's own program rewrote, as the uninterrupted run does.

A booted `IMachineRuntime` (a diegetic screen's cartridge/cabinet—
`Puck.Abstractions.Machines`) is CORE state, not presentation-fed, but this
project carries no reference to the emulator cores or `Puck.SdfVm`—a
machine is a mounted guest, like a WASM addon. `IWorldMachineHost`, defined
here, is every member `WorldServer` and every offline re-drive (the replay
tape/inspector, a spawned `WorldInstanceHost` row) reach a booted machine
through; the concrete `WorldMachineHost`—the boot/step/cable-link/reconfigure/
hardware-access machinery over the `IMachineEngine`s the composed extensions
contribute—lives in [`Puck.World.Machines`](../Puck.World.Machines/README.md)
(which references this project, never the reverse) and is constructed by the composition root, a
peer DI singleton `WorldServer` takes as a constructor parameter typed
`IWorldMachineHost`, never a private field it builds, so the container
disposes the machines it holds. A caller inside this project that needs to
build one (a spawned instance's empty host, an offline re-drive's shadow
host) is handed a `Func<IReadOnlyList<WorldScreen>, IEnumerable<IMachineEngine>,
string?, WorldOutputHub?, IWorldMachineHost>` factory by the composition
root—the same "the server calls out, the composition root supplies the
capability" shape `IWorldAddonHost`'s `addonHostFactory` uses.

Stepping runs inside `WorldServer.Step`, immediately after
`WorldEngagement.FoldTick`, fed that tick's per-screen pads directly
(`WorldEngagement.BuildPadSnapshot()`, in-process—no client/wire
round-trip). A screen owns no machine: content mounts only into a declared
machine through its provider operations, from a file in its `contentFolders`.
`screen.select`/`.link`/`.unlink` submit a `WorldScreenOp`
(`Puck.World.Protocol`) through the ordered submission domain
(`ServerLinkSubmissions.SubmitScreenOp`), applied SYNCHRONOUSLY like `Command`/`Grant`/
`Revoke` and checked against the ordinary grant table (`Control` over
`screen:<n>`) before the host is touched; selection boots nothing. A content
path ending in `.puck` names authored cartridge source; its provider resolves
imports and compiles it. A path ending in the .cartridge.json suffix names a `puck.cartridge.v1`
document: the host compiles it through the engine's own forge, boots the
compiled image, and records a `WorldMachineCartridge` (the source's canonical
hash and the image's hash) on `WorldMachineState.Cartridge` for
`screen.state`; a forge refusal is the operation's fault, verbatim. Declared cable links
(`IWorldMachineHost.ReconcileLinks`) are established/torn down at
construction (for a link declared in the boot document itself) AND on every
`WorldDocument.Install` (every live mutation and every whole-document
rebuild)—never only once; the reconcile itself is two-phase and atomic
per call (every stale-or-changed declared link tears down FIRST, complete,
before anything (re-)establishes), so a re-shape that moves a screen from
one declared link to another within the SAME reconcile always succeeds
rather than silently failing while the old link still owns the screen.
Every op rides the replay tape (`WorldReplayEntry.ScreenOp`), and
`replay.record` starts a tape from the boot image only while nothing has moved
the live state off it: no world tick, no pumped addon
(`WorldServer.AnyAddonEverPumped`), no stepped machine (`AnyMachineEverPumped`)
and no screen op reaching host dispatch (`AnyScreenOpEverApplied`; a named
machine operation sets that latch too when it reaches its runtime commit
barrier, even if the provider then faults). Past that point the tape starts
from an authority checkpoint taken at the arm
(`WorldReplaySnapshot.StartCheckpoint`). The checkpoint holds the machine cores,
every screen slot's selector and link membership, the link rows
(`WorldMachineHostCheckpoint`), the named bindings' memo and the live sessions,
and the offline replay and the live drive restore them into their hosts. A
state the checkpoint cannot capture refuses the arm by name
(`ReplayRefusal.StartNotCheckpointable`): an interrupted guest's incomplete tick, a stepped
machine without checkpoint support, a coupled link or rewind history.
`Puck.World.WorldScreenBinder`
is a pure reader of this type's outputs for presentation (a machine source
instance's upload writes an output's frames, `WriteFrame`, and the light
lights the room) and still owns the genuinely presentation
screen sources (test pattern, authored QR, webcam, compositor capture,
jumbotron view) that are not this type's concern. See
[`Puck.World.Machines`](../Puck.World.Machines/README.md) for the concrete host's
boot, link and content mechanics.

### Machine memory bindings (`WorldServer.NamedMachineMemory.cs`)

`machines[].memory` (`WorldMachineMemory`) is the one binding surface between
a named machine's hardware and an Int `state.world` cell. Each binding names
its provider address space, a raw address or exported symbol, and a scalar
format. `WorldMachineHost.Bindings.cs` resolves the address and checks the
provider's supported range, widths and access modes when preparing the machine.

`SyncNamedMachineMemory` visits the bindings in document order once per tick,
after rules and before `IWorldMachineHost.Advance`. A `Write` binding reads
the cell through `WorldStateReader.TryRead`, encodes it under the declared
conversion policy, and sends it through `IWorldMachineHost.WriteHardware`.
A `Read` binding uses `Inspect` and mirrors the decoded value through
`WorldMutation.UpsertStateCell` as `Principal.World`, delivering accepted
changes through `WorldDocument.DeliverPending`.

Observations belong to the machine name, binding name and instance generation.
`MachineBindingState` exposes availability, the last accepted value and the
provider or conversion refusal. Unavailable observations retain their last
accepted value. The default `onChange` policy skips an unchanged read's cell
mutation and an unchanged, successfully delivered write's hardware access;
`everyTick` explicitly requests repeated transfers.

## The addon host seam (`IWorldAddonHost.cs`, `WorldAddonReceipt.cs`)

`IWorldAddonHost` is every member this project calls on the mounted addon
guest host—the three tick-boundary pump points above, the
`TryPrepare`/`Commit`/`Finish` prepare/commit/publish transaction
`TryApplyMutation` (the `UpsertAddon`/`RemoveAddon` mutation's own last
fallible gate, refusing by name first when no host is attached at all),
`ApplyRebuild` (unconditional, for `world.reset`/`.load`/`.reload`),
`WorldAddonRuntime.TryCreate` (boot), and `ApplyUndo` each call, mutation
completion, and the undeclared-granted-channel disclosure. `Commit` is pure
reference adoption; `Finish`—narration and superseded-guest disposal—
runs only after the caller's own document/journal publication is durable,
so neither can unwind it. The opaque plan
crossing `TryPrepare`/`Commit` implements `IWorldAddonPreparedPlan`
(`IWorldAddonPreparedPlan.cs`), a bare `IDisposable` marker (plus a
`MountedCount` this project pre-sizes its per-tick addon contention
tracking against) this project declares so it never names the concrete
plan shape either.
`WorldServer` holds the host as `m_addons` and never names the concrete host
type; `WorldReplaySnapshot.Drive` takes an `addonHostFactory` delegate so an
offline re-drive can mount its own fresh guest set. `WorldAddonReceipt`
(one mounted guest's recorded-at-mount name/hash/fuel) stays here rather
than in `Puck.World.Addons` because this project owns the replay tape that
persists it. The concrete host—`WorldAddonRuntime`, the mount sequence,
the WASM guest ABI decode, the addon.mutate refusal catalog—is
[`Puck.World.Addons`](../Puck.World.Addons/README.md).

## Identity facts (`WorldRuleHost.IdentityFacts.cs`)

A world declaring the reserved `identity` lane row (`WorldIdentityFactLane`, a
keyed `int` row in `state.world`) carries each seated identity's facts in that
body's cells, keyed `<bodyIndex>-<fact>`. The mirror runs once per tick at the
start of the tick's rule evaluation, before any rule reads: a body whose
`Profile` reference or whose identity's `FactsRevision` moved since the last
sync reloads its lane—its cells the identity does not carry are written 0,
every fact the identity carries lands as a lane write—through the same arena
door a rule's own cell write takes, and rides the end-of-tick export like any
rule-written cell. A
lane write that would leave a cell as it is queues nothing, so a quiet tick
moves no row version. Cells are never removed: a HUD binding a lane cell must
find it declared, and the row's authored `capacity` bounds bodies times facts.

Both of the arena's slot lanes are sized from `bodies.capacity`, because
both are per-body: a body's named action state rides the participant lane for a
`state.body` declaration and the identity lane for a `state.identity` one, each
at the body's own entity index. `Puck.World.Schema`'s `WorldSlotLanes.Options`
is the one function that says so, and every host that builds an arena over a
world document calls it — this server, a compose's throwaway arena, a transform
preflight, and `Puck.World.Browser`'s own session. A host that sized them
differently could not have its arena hash compared with another's, because the
lane widths are folded columns of `StateArena.ComputeHash`.

The mirror caches the lane handle for the current rule catalog. Row selection,
key enumeration, and unchanged-value checks use its document-lane ordinal;
installing another catalog refreshes the handle before the lane is read again.

`setIdentityFact` (`WorldIdentityFactEffect`) resolves its body like `pose` does,
refuses by name a body driving under no identity (`IdentityUnbound`—
an anonymous seat's fact is refused, never minted), a document declaring no
lane, a faulted expression, or a lane write the row refuses
(`IdentityFactUnwritable`, carrying the write's own reason; the lane cell is
minted only when the lane holds none under the key), writes the lane cell
when the value differs (`Applied`; an unchanged value is `Skipped` and costs a
quiet tick what an unchanged ordinary write costs), and writes the fact on
the identity's row through `WorldOwnedWorlds.TrySetFact`—the one door
the console's `identity.fact.set` shares—which saves an identity this catalog
owns only when its row changed, and keeps a visitor's fact on the travelling
row of the projection it arrived as, never saving the visitor here. Inside a transaction the persist waits on the commit: a
preflight scope stacks its pending facts beside the frame's own journal marks
and a discarded scope drops them. The identity's `FactsRevision` moves on
every row change, so a console write reaches the lane on the next tick without
a second mirror path; the replay tape pins a seat identity's name and rates and
not its facts, so a re-drive of a tape recorded with a non-empty lane diverges at the
lane the way it does at a durable identity slot.

## Owned worlds and storage

`WorldOwnedWorlds` loads one `puck.world.definition.v1` file per identity from
`owned-worlds` beneath the state root, plus any hand-placed imported document
under its `owned-worlds/basis/` subdirectory (outside the catalog's own
directory glob, so a link never enumerates as a second owned world). A document
whose BYTES are not a `puck.world.definition.v1` document is DISCARDED, not tolerated:
the file moves once into `owned-worlds/unloadable/` (also outside the glob, so
it never enumerates again). Nothing distinguishes a retired document shape from
a corrupt file here, so neither is silently eaten and neither is migrated. A
refusal that can answer differently on the next boot—unreadable file, absent
file, unresolved import, or a validation claim resting on an adjacency
neighbour—is NOT discarded: those files stay where they are and are only
named, because the neighbour resolver reads the same directory a sweep would
empty. Each half reports as one stderr line grouping file names by their shared
reason, with the path stripped out of the reason. A quarantine destination that
is already taken takes an ordinal suffix rather than overwriting the earlier
copy, and the seeding pass that fills an emptied catalog from
`seatDefaults.identities` skips any id whose catalog path is occupied by a
file or directory, so a document left behind keeps its bytes and a stray
directory cannot crash startup, and `identity.create` refuses an id whose catalog
path is occupied for the same reason. `WorldOwnedWorlds.Discarded` and
`identity.list`'s `discarded=` column are the read-back for the disposals;
`WorldOwnedWorlds.Refused` and `identity.list`'s `refused=` column are the
read-back for the documents left in place. The
machine-local installation id stays separate in `machine.id`; controller
recognition is stored through named text state rows in the owned world.
`--user-id` and `--state-dir` still resolve who is playing and where those
worlds live. `WorldOwnedWorldSync` pushes and pulls those documents against the
per-user cloud container—one blob per world tip under `puck/worlds/`, ETag-guarded,
refuse-and-surface—when the composition root wires a store and a resolved
identity. A world with imports pushes and pulls every document it composes, not
just its flattened tip: each imported document lives under its own
`puck/worlds/basis/{name}` key, and a pull of a composed document writes each
one to the local `basis/` subdirectory (never a flattened file), rewriting the
tip's import names to match, so the next save keeps writing a delta. Cloud
version tokens persist in `owned-worlds/sync-state.json` (tips and imported
documents tracked separately), and the `storage.push`/
`storage.pull`/`storage.status`/`storage.credential` verbs in `Puck.World`
drive and echo it.
`IObjectBlobStore` also exposes `ListAsync(target, objectId, keyPrefix)` (the
object-relative keys beneath a key path, matched by whole path segment—the same
key space a read or write address carries, whichever route served the list); a
whole-catalog `storage.pull` uses it to list the cloud `puck/worlds/` namespace
and DISCOVER worlds the catalog has never seen.

The store is whatever the deployment's `--storage-config-file` selects: an
installed storage provider's `type` and settings, built into an
`ObjectStorageTarget` before the World composes. This README names no provider.
A store that cannot serve a list refuses whole-catalog discovery by name rather
than reporting an empty catalog, and a 404 is "nothing written yet" only where
the store itself creates containers. Azure Blob's edge and direct-list shapes
are its provider's own
([`azure.blob` storage](../Puck.World.Azure/README.md#azure-blob-storage)).

`WorldDocumentName` (in `Puck.World.Schema`, because the earliest door that
has to enforce it is document validation) is the id↔file/blob-name mapping. It
escapes nothing: it takes a `SafeName`, whose fixed reserved-character set
(rather than `Path.GetInvalidFileNameChars()`) is what makes two machines on
different operating systems agree on the name an id maps to. That makes the
mapping injective into file-name STRINGS, which is not the same as into storage
LOCATIONS—the local catalog directory resolves names case-insensitively, while
the cloud object namespace is case-sensitive—so one id names one location only
under a **case-insensitive** uniqueness rule, held at every door: the document's
authored `seatDefaults.identities` seeds (refused by
`WorldDefinitionValidator`, so a case-variant pair never reaches disk),
`identity.create`, and adoption from a pull. The directory load holds the same
rule from the other side: a file whose name is not the one its declared id maps
to—ignoring case, because the filesystem's own resolution ignores it—is
refused and left where it is, so a case-only rename of a catalog file is
admitted rather than wedging the catalog. A pull additionally refuses a cloud document whose own
`identity.id` is not the id whose key was read, since adopting it would file the
document under one name and its version token under another; a listed cloud name
the mapping could never emit belongs to no reachable id and refuses by name in
the pull's outcome list rather than being silently dropped.

`storage.status`'s `lastWrite` reports the last push's actual outcome—`ok`,
`precondition-failed`, or `failed`—not the precondition bit alone.

The identity half is `Puck.World`'s `IPlayerStorageIdentityResolver`
(`WorldStorageIdentity.cs`)—an authored `storage.userId` / `--user-id`
override, or the local-only decline. How the store authenticates is its
provider's concern; `storage.credential` asks the configured store
(`IObjectBlobStore.ProbeAccessAsync`) whether this machine could reach it and
records the verdict for `storage.status`. Parsing a
STORAGE access token for identity remains ruled out—it says what a credential
is scoped to, never who is playing.

## Hosted worlds and the authority store

A hosted authority's root and every candidate it names live privately under
`private/puck/hosted/{world}/authority/`: one mutable `root` plus immutable,
content-addressed definition, checkpoint, journal, receipt, and receipt-index
blobs. A world with no root has no published authority: the first unowned
publication creates the root with a create-only write. No authority state is
published through the public content edge.

`IWorldAuthorityStore` (`WorldAuthorityBlobStore` over `IObjectBlobStore`) is
programmed against opaque encoded bytes throughout. `AcquireActivationAsync`
advances the epoch and unique fence token in the one root CAS; every writer
operation is bound to that fence, so a paused writer cannot publish after a
takeover. `WriteCheckpointAsync` accepts the caller's captured absolute journal
sequence and preserves the newer suffix when publishing. An omitted or stale
watermark refuses while a later tail exists. A root names the newest immutable
journal segment. Each segment names its predecessor, and recovery stops at
the checkpoint watermark, including when it falls inside a segment.
Checkpoint publication retires covered segments and keeps the current and
previous images. Release recovery roots have separate protected payloads. Successful writes expose
the committed root snapshot and watermark through `PublishedRoot`.
`LoadRecoveryAsync` verifies the root, its immutable checkpoint/journal blobs,
and its root-qualified validated definition as one coherent view, and retains
that validation as `WorldAuthorityRecovery.Admission` so an activation installs
the programs it already compiled. The store's `machines` catalog is what the
read validates against, so it must be the catalog the hosting activation's
machine host carries; without one, provider checks are deferred and the
activation admits for itself. Receipt nodes
retain actor/payload-bound operation ids, while a rooted immutable index makes
replay lookup bounded; applied and refused receipts use the same durable chain.
`WorldAuthorityCheckpointCodec` still owns decoding the unchanged checkpoint
payload bytes.

`WorldHostedOrigin` (a `WorldDocumentOrigin` arm beside `WorldFileOrigin`)
awaits hosted definition and neighbour reads through `LoadAsync` and
`WorldDefinitionLoader.LoadAsync`. The synchronous `TryLoad` entry delegates to
that same path. A
hosted definition is always stored already composed, so this load never
resolves imports—and resolves its own `references[]` through
`WorldStorageNeighbourResolver`'s hosted-namespace arm
(`WorldStorageNamespace.Hosted`), the same resolver the owned-worlds catalog
uses with its default namespace.

Stored neighbours use `WorldDefinitionFileSource.TryParseDocument` to bind
creation expressions such as `state.strideCadence`, check the schema, and apply
migrations before producing seam attestations. Neither unrelated local settings
nor recursive adjacency claims are validated while resolving a neighbour. The
loading world's own full validation still runs before activation.

## Deterministic replay (`WorldReplayTape.cs`, `WorldReplayTape.Drive.cs`, `WorldReplaySnapshot.cs`)

The `replay.*` verb surface (`WorldReplayCommandModule`) lives in
[`Puck.World.Console`](../Puck.World.Console/README.md); it holds this
project's `WorldReplayTape`, `WorldReplayInspector`, and
`WorldReplayEntryDescriber` by their public surface, the same way every other
moved module reaches a Server type it does not own. The tape's per-tick capture
also feeds the [in-session history](#in-session-history-worldhistorycs-worldreplaytapecapturecs).

`replay.drive <name> [to <tick>]` re-drives a saved tape into the running
session: a forced `world.load` of the embedded definition plus the complete
boot authority checkpoint from a shadow server the recorded seats joined reset
the live world. This resets clocks, decisions, latches, fields,
grants, held input, and population together. `WorldServer.Advance` continues
from the restored clock; console waits retain a separate monotonic host-work
count, and local route epochs refresh so input can resume immediately.
Live replay refuses unresolved transfer reservations or
credentials, remote occupants, queued, in-doubt or forwarded transfers, and a
tape that lands arrivals or departs travelers to another authority. A tape owns
one authority's inputs; it cannot rewind obligations held by another world.
A crossing through a portal pair standing in the replaying world re-applies from
its tape entry, and while the row drives its tape the host's portal and
adjacency scans observe its faces (keeping the occupancy latch current) but
mint no transfer, which would move the body a second time.
The ownership check and reset share the authority gate, so concurrent
federation ingress cannot reserve between them.
`WorldServerStepShell` feeds one recorded
tick through `WorldReplaySnapshot.ApplyRecordedTick` ahead of each live step
(the same apply the offline drive uses), `LoopbackTransport.InputMasked`
drops local seat intents and commands for the drive's span, and the first
live-vs-recorded hash divergence is narrated on stderr without stopping.
`replay.fork <name> <tick> <new>` fast-forwards the same drive to `<tick>`
(a burst of recorded ticks per shell call, ending early on the host's next
barrier: a `world.at` or schedule line, a `world.wait` release, a capture row
or the test run's export, so each hook fires on its own tick;
`WorldReplayTape.FastForwardBurstBefore`) and hands over to a recording
whose leading tick groups are the parent's, with `ForkedFrom` in the header;
the child is standalone. When a drive ends, cancelled or at its target, every
local seat whose id and mobility `WorldServer.HomeSeatIdentity` resolves to an
identity this authority's catalog owns rebinds from the drive's detached copy to
that identity, narrating the copy's differences on `replay.profile`. A fork
therefore continues on an identity its tape's boot image does not pin, and
records one `SeatIdentity` entry per rebound seat at the head of its first tick,
carrying that identity's projection; a re-drive applies it before that tick's
step, in a detached identity that saves nothing, and refuses by name
(`ReplayRefusal.SeatSwitchRefused`) a switch naming a seat the re-drive's
population does not hold. `replay.record <name>` captures the running session's record-start definition,
active seats, mounted-guest receipts, and the per-tick server-input stream,
while sampling both the LIVE population hash and authoritative state-system
hash; `replay.stop`
persists `<name>.puckreplay` and re-drives it once; `replay.verify <name>`
rehydrates a fresh boot-image world, re-drives the stream offline, and
reports MATCH or MISMATCH naming the first divergent tick (tick 0 indicts the
starting state; any later tick is a real trajectory divergence). A receipt
disagreement—the live tree moved past the recording—refuses loudly with
no verdict; a recorded mutation's accept/refuse outcome disagreeing with what
the replay's own apply pipeline produces refuses loudly by name too
(`MutationOutcomeMismatch`—see [the addon host seam](IWorldAddonHost.cs)'s prepare/commit
transaction); a codec defect (`Puck.World.Protocol.WorldReplayCodecException`)
reports as a host bug, never folded into either refusal. `replay.inspect <name>
[<from>-<to>] [--all] [--poses]` (`WorldReplayInspector.cs`,
`WorldReplayEntryDescriber.cs`) is the tape's read-back: the header facts,
then one line per tick carrying the recorded hash beside what changed that
tick (authority entries, intent channel edges); `--poses` re-drives through
the same `Drive` and prints each active body's pose per line, naming the
first pose-divergent tick. The MATCH/MISMATCH verdict uses the authoritative
trace; the pose trace remains the human-readable trajectory diagnostic.
Presentation (screen pixels,
cameras, overlays, audio) is excluded by design: a match proves the covered
state-system lanes, not the whole document, grant table, HUD, or machine cores. Known scope limit—the tape
captures eleven of the thirteen envelope payload kinds (command, grant,
revoke, session, designation, rebuild, mutation, undo, composition, query, and
screen-op). `Lever` is live presentation state with no capture point, and a
machine `Operation` is refused while a recording runs, since the format does not
capture provider operations. The tape also captures intents and the two
peer-lifecycle server events—carried in
game design docs. A capture armed mid-session
starts from the checkpoint taken at the arm (`WorldReplayTape.Start.cs`,
`WorldReplaySnapshot.Start.cs`). A checkpoint holds no owned identity and the
tape's leaves out the host row, so its seats carry their identities as
projections, and the re-drive restores it with `bindHomeSeats: false`. Its tick 0
therefore indicts the checkpoint, never a boot image. Input the history's capture
already held for the open tick when the recording armed has reached the server,
and the checkpoint holds it, so the recording's first tick leaves it out.

A post-boot arm captures the guests' live memory and host continuations through
the ordinary checkpoint boundary (`WorldPersistence.TryCaptureReplayStart`).
Arming changes no guest, input controller or held channel. The re-drive restores
that exact image; it never records an addon restart as an independent event.

Each authority tapes its own half of a crossing: a source its departure
(`Transfer`, naming the target authority and the slots that left), a
destination its arrival (`Arrival`, landed again through the shadow's own
escrow) and the ordered timed input its forwarded and federated travelers
drove it with (`FederatedIntents`). That leaf carries queued packets and the
accepted held baseline; replay never re-executes a packet's events on later held
ticks. Pending input and holds also participate in the checkpoint and input
hash. Socket leases are transport-local; replacing an attachment cancels the
old episode. `replay.record` arms a companion tape on
every other row of the host (`WorldReplayTape.Companions.cs`,
`WorldInstanceHost.CrossingTapes.cs`) and writes the set in one file;
verification re-drives the tape and every companion a crossing involves and
pairs each crossing's halves by handoff token (`WorldReplaySetVerdict.cs`),
reporting a crossing whose other half is on a remote or untaped authority as not
verified.

## In-session history (`WorldHistory*.cs`, `WorldReplayTape.Capture.cs`)

`world.history` (`WorldHistoryCommandModule` in
[`Puck.World.Console`](../Puck.World.Console/README.md)) is deterministic time
travel over a running world, built on the tape rather than beside it. Each row
keeps its own history (`WorldInstance.History`) over its own tape: the boot
row's is the host's, and `WorldHistory.TryOpen` opens another row's beside it,
sharing the machine engines and state root and making the row's tape when it
has none (`WorldReplayTape.RowTape`). A history is off until switched on, and
off it holds no keyframe, no input and no taps, so an opened row costs one
object; on, each row's history is charged to the memory account under its own
`world.history` owner within its own ceiling (64 MiB unless named), so a
process holds at most the sum of the ceilings of the rows switched on. A row's
history is switched off when the row retires.
The tape's capture (`WorldReplayTape.Capture.cs`) attaches its taps while a
recording is armed or a `WorldHistory` is on, and closes one
`WorldReplayTickInput` per tick for both, so the history holds the tape's own
entries and never a second input format. A tick only the history captures
reuses the capture's lists; a recording keeps them.

The history is a ring of keyframe spans. Each span starts at an authority
checkpoint (`TryCaptureCheckpoint`, encoded by `WorldAuthorityCheckpointCodec`)
and holds each following tick's authority entries, intents, step width, and the
authoritative hash the tick reached. Keyframes live in a
`WorldHistoryChunkStore`: each encoded keyframe is cut into content-defined
chunks (a gear rolling hash picks the boundaries, so an edit moves only the
chunks around it) and each distinct chunk is held once, reference-counted, so a
keyframe costs the regions that changed since the ones already held. The
window's shape is a function of ticks alone: a keyframe every simulated second
at the document's rate, and the oldest span evicted once the next one alone
reaches the window's length behind the head (60 seconds unless
`world.history on <seconds>` names another). A seat reads the window, steps
through it and is told which keyframe a seek restored, and a keyframe's bytes
count every row, withheld ones included, so no keyframe tick, window bound or
re-simulated count may follow them. The memory ceiling (64 MiB unless
`world.history on <seconds> <MiB>` names another) evicts earlier only when the
window does not fit it, a resource limit outside the disclosure guarantee. The
checkpoint capture serializes the journal base only when the base object moved,
and the codec writes a base byte-identical to the live document once. A span's per-tick arrays are sized for its interval on the keyframe
tick, so a tick that captures no keyframe allocates nothing. A keyframe the
boundary refuses (a buffered edit, an open arena scope, an engagement) is
counted as deferred and retried at the next tick.

`TrySeek` restores the latest keyframe at or before its target, or keeps the
live state when the target lies ahead of the cursor in the same span, and
re-simulates the recorded ticks through `WorldReplaySnapshot.ApplyRecordedTick`,
`WorldServer.Advance`, and `FoldJournal`, the order the step shell takes.
The restore's own proof is the keyframe tick's recorded hash; each re-simulated
tick is proved against its recorded hash and mutation outcomes, and the first
disagreement is reported by tick. A keyframe whose base, journal, and solid
revision are the live document's restores in place and keeps the live base and
journal by identity; otherwise the keyframe's document is installed through the
forced load door first, as a replay drive does. Either way a prepared arena
restores exactly the captured key ledger, including retained names absent from
the authored rows, even when an intervening relayout reordered the live keys.
Each keyframe keeps its asset directory, and its music checkpoint includes any
armed transition. A machine host restores over its running machines
(`IWorldMachineCheckpointHost`), and the named bindings' on-change memo is
replaced by the keyframe's. Machine cores are outside the authoritative hash, so
the proof covers what they fed into world state and not the cores themselves; the
history keeps no per-tick machine digest, which would wait on every queued machine
worker every tick. When the world has stepped a machine, the seek's verdict says
its cores were not compared (`WorldHistorySeekReport.MachineCoresOutsideProof`). The capture
is suspended for the re-simulation, and a seek delivers once: the output hub
withholds every timeline delivery for the seek's span
(`WorldOutputHub.WithholdsTimeline`, set and cleared beside `EnterReplay`), so
neither the restore, nor a load-door install, nor any re-simulated tick's state
or snapshot reaches a viewer, a session or a federation projection. A recorded
composition a re-simulated tick re-applies is withheld too: a composition is a
presentation override the history does not rewind, so the viewer keeps the one
it holds. Session levers are not recorded, so a seek never re-applies one. The restored
timeline is then delivered once, the definition and the target tick's snapshot
(`WorldTick.PresentRestoredTimeline`), through both the in-place and the
load-door restore, and `TimelineRestored` refreshes the local route epochs
(`HistorySeekDeliveryLawTests`). A re-simulated step sets `ReplaysInput`, so nothing is
forwarded through a portal to a world that is not rewinding. Save effects are
suppressed during the seek. Providers from the abandoned timeline are retired;
an explicit extension epoch admits fresh providers when the host is ready.

The first live tick taken while the cursor sits behind the head replaces the
recorded future: it is discarded, or kept as a named `WorldHistoryBranch` (the
tape's tick groups, their hashes and step widths from the fork) when
`TryArmBranch` named one.

A kept branch goes somewhere (`WorldHistory.Branches.cs`). `TrySwitch` moves the
live world to the branch's fork exactly as a seek does, under the same refusals
plus the branch's own recorded entries. It keeps the future after the fork as a
branch under the same name, then re-simulates the branch's ticks through
`StepRecorded`. Each tick is proved against the hash the branch recorded and
appended to the window as the timeline that now stands, keyframing on the
interval. `TryBranchTape` drafts the branch as a tape that starts from the
keyframe checkpoint at or before the fork, without its owned-world section. The
tape carries the timeline's ticks to the fork, then the branch's, and its
`ForkedFrom` names `world.history` and the number of ticks copied from the
timeline. `TrySaveBranch` writes it through `WorldReplayTape.SaveDraft`, which
re-drives the draft once and keeps that re-drive's pose trace (the history
records authoritative hashes only).

The scrubber row reads what the history publishes (`WorldHistory.Row.cs`). At the
end of every closed tick, seek, switch and cleared window, the step thread copies
the window, the cursor, the keyframe ticks and the kept branches into reused
buffers under a lock. `TryReadRow` copies them out for a presentation thread,
sampling at most `RowKeyframes` keyframes evenly, and `TryTickAt` turns a
fraction of the window into a tick. `TryAuthorize` checks
`WorldCapability.Control` over `GrantSubject.History`, the check every bindable
`world.history` form runs under the pressing seat's principal. `Pointer` is the
`IWorldHistoryPointer` a presented host attaches, which `world.history.drag`
reads.

`TryDiff` and `TryReplayEdit` never touch the live world. Each opens a
`WorldHistoryShadow` — `WorldServer.FromCheckpoint` over a keyframe, its own
machine host, and a scratch owned-world catalog under the state root — and
re-simulates there. A diff images both ticks (`WorldHistoryImage`: every
authoritative component's digest folded alone, every active body's pose lanes,
every stored cell's resolved value through `WorldStateExport.VisitResolvedCells`,
and every field cell) and reports exactly what differs (`WorldHistoryDiff`, with
a one-line JSON machine form). A replay-edit runs an unedited control shadow and
an edited one in lockstep; the edits — the document changes submitted since the
cursor's tick closed, or those recorded at the cursor's tick — land ahead of the
first tick of the span, and the first tick whose authoritative hash leaves the
recording is reported with the diff there. `OpenShadow`, `Resimulate` (with an
input rewrite), `RecordedInput`, and `RecordedHash` are public, so a tool
composes its own what-if over the window.

A seek is refused by name while a recording captures the timeline or a drive
holds it, while input submitted since the cursor's tick closed has not run, while
a buffered edit, ordered submission or provider contribution is pending, across
a crossing, an arrival, a session event, a federated traveler or a remote peer in
the window, and while a remote occupant, transfer obligation or engagement
depends on the timeline. The checks and restore share the authority gate.
Stepped machines without checkpoint support refuse both capture and seek. A live
session does not: the keyframe carries every admitted session, and the restore
reaches its observer only through `WorldServer.RewindStreams`, which opens the
next span of every stream the world delivers, so the observer drops what the
replaced timeline showed and draws the restored world only under a proof issued
afresh. The local client reads the fan-out through the same kind of ingress
(`WorldStreamIngress`), so the restored timeline's first record starts every
body's interpolation over before it is applied: the first restored snapshot
seeds both pose endpoints and drops correction offsets. A session opening, ending or embodying inside the span is a recorded
session event and refuses the seek.
A keyframe also refuses when the document's score differs from the running boot
music plan. Owned documents retain their individual asset directories in the
checkpoint, and shadow machine hosts resolve beside the keyframe's directory.
Recorded spans refuse addon edits and require load/reload content to match its
recorded hash before seek, diff or replay-edit begins. A live neighbour linked
through an adjacency is
re-read as it stands now: seam contact with a neighbour that has moved since
shows up as the divergence the per-tick proof names.

`tests/Puck.World.Tests/InSessionHistoryLawTests.cs` holds the laws: a seek to every
tick of the window, then a seeded scatter of jumps, reproduces the hash the live
run reached, across seeds on the fixture, `snake`, and the shipped island; a
keyframe from the wrong span and input fed in the wrong order each fail the
proof; a branch resumed behind the head is the run that took that path; a diff
reports exactly the changed cells; a replay-edit names its landing tick and a
no-op edit names none; the budget holds and counts its evictions; a later
keyframe adds only what changed; and a steady recorded tick allocates nothing.
`HistoryBoundaryLawTests.cs` holds the boundary laws, and
`HistoryRefusalLawTests.cs` the read-once rule and the refusals: a recorded
reload is read once, by the preflight, and a live seek, a diff's shadow and
both of a replay-edit's runs re-apply those verified bytes, so a file that
changes after the read can neither refuse from inside a step nor reach the
world; a live tick behind the head cuts the future before it appends; a replay-edit
refuses a span it cannot re-simulate and an edit it cannot move; and a live
session at the keyframe and a recorded session event each refuse on their own.

## Verifying a change here

No build gate covers this project's behavior; verify by RUNNING `Puck.World`
over stdin. The apply pipeline's all-or-nothing contract (a mutation that
fails whole-document validation leaves the live definition byte-identical)—
the same gate `WorldPersistence.ApplyUndo`'s journal-replay loop passes each kept
entry through—is proven in-process by
`tests/Puck.World.Server.Tests/MutationAllOrNothingLawTests.cs`; that suite does not
construct a genuine mid-replay validation failure, so the replay loop's own
early-return is unproven beyond code inspection.

No committed battery covers the ordered-domain envelope's ordering
contract. Verify it live instead: one stdin batch interleaving a grant and
the command that needs it, plus the reversed order as the discriminating
control.

Principal/grant enforcement (denial/control pairs per player-facing verb) is
proved by `AuthorityAdministrationLawTests`, `EngageAuthorityLawTests`, and
`ControlApplicationLawTests` in
`tests/Puck.World.Server.Tests`.

A change that moves simulation math is expected to change replay hashes;
re-record any persisted tape it invalidates in the same change (`AGENTS.md`
rule 4).

The quarantined canaries under `experimental/tests/Puck.World.Canaries` record
the adjacency and federation proofs as prior art: `four-corners-sharded` starts
five separate `Puck.World` processes (four ground worlds plus the floating
island), crosses one traveler from `nw` onto `ne`'s own process, and records a
tape on each of those two authorities; `seamless-four-corners-circuit` covers
the four-hop ring colocated in one process; and `seamless-adjacency` covers
generation-addressed forwarding. `puck test` runs no federated canary, so an
adjacency or federation change proves itself in this suite's laws.

Verify a network-transport change by running two `Puck.World` processes: a
headless host (`--headless --listen <ip:port> --state-dir <tmp>`) and a
`--connect <ip:port>` client, both scripted over stdin—`world.peers`/
`world.grants peer:<index>:<generation>` on the host prove admission and the
disconnect-driven revoke; the client's own query replies prove the Completion
lane round-trips. No persisted battery exists for this yet (a live owner
conversation about runner disposition); do not add one without asking.

Discrete tabletop and tactics state is folded by `WorldArenaTransforms` — one
resolved operation applied through the arena kernels a rule firing fires through
— and installed through the existing mutation journal and transaction preflight. `Puck.State`'s
`BoardQueries` reads immutable topology and caller-owned value spans; physical fields remain a separate runtime
allocation. `StateObservations(row)` passes `observe state:<row>` and then the
row/cell audience policy for the authenticated submission stamp. Observation
payloads carry literal cells only. See the
[document contract](../Puck.World.Schema/README.md#discrete-boards-cards-and-turns)
for topology addressing, phases, private draws, knowledge refresh, and limits.

## Documentation

📚 [Worlds and federation](../../docs/overview.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)

Named physical regions are exposed as `WorldPopulation.FieldRegions`; each owns
one `FieldLattice`, with named physical-cell deltas and checkpoint field identities.
Every consumer (solids, navigation, medium sampling, rules and responses) resolves
the row's owning region. A full physical primer includes all regions together.
Body-coupled reactions see only bodies within their region's coupling bounds.
Exposure rows shared by separated regions therefore keep the containing region's
sample on its own cadence. A body leaving every region that exposes a row clears
that row on the next tick, even if those regions' cadences are idle; no contribution
cache is persisted. Region traversal and name lookup use indexed loops, and
transform nodes reuse installed scalar workspaces. The warm regional sampling,
lookup and transform-step law measures zero allocated bytes.
Checkpoint restore reinstalls compatible field programs against the restored
`StateCatalog` before restoring cells: handles from the old catalog cannot execute
a continuation. The region's live `travelResistance` scalar is sampled before
body integration; see the schema README's fields section for bounds and overlap.
