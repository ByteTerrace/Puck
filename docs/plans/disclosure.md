# Disclosure

Information-flow noninterference across state reads, writes, declarations, presentation and derived products: a recipient's delivered bytes, outcomes and pixels depend only on what its grants entitle it to observe (`puck disclosure`, `WorldRecipientView`, `WorldDeliveryCursor`). [The guarantee, and to whom it is made](../decisions/state-and-language.md#what-is-guaranteed-and-to-whom), and every decision built so far, are in the state and language decisions; this plan holds the open work.

## The console surface

Every registered console verb declares who it answers (`CommandAudience`, no
default: the factories require it and `CommandRegistry` refuses
`CommandAudience.Unspecified` by name at construction), and the registry's one
predicate (`CommandAudienceExtensions.Admits`) refuses the rest before a handler
runs. The audit below covers every verb whose audience admits a seat or anyone
(`Anyone`, or `Local` for a verb that touches the host machine) and asks one
question of each: can any part of its answer (text, value, count, tick or byte
length) derive from a row the caller cannot read whole? The evidence is
`worlds/debug/verbs-disclosure.puck`, a harness fixture whose variants differ
only in `vault`, a row only seat1 reads (empty, one small cell, or forty large
ones rewritten every twenty ticks): seat2 runs the history and replay verbs and
the read-backs in order, and the fuzzer draws 1600 lines over every verb anyone
may run. The five game fixtures draw over the same verbs against placements,
rules, search and sessions.
Verbs a headless World does not register (the renderer, audio and capture
levers) are judged from their source.
This records the earlier audit, not proof of closure: decision 3a's W6–W8
reopen the console writes, HUD templates and parked-body handler. Its D0a
adds their missing argument and principal combinations to this same harness.

D1 separates `Host` from `Operator`: resources, file-backed replay,
pipeline loading, instance lifecycle and wire diagnostics use Host. Operator
dispatch resolves the addressed world and asks its live Operate predicate;
peer reporting exposes endpoints and verified identities only to the host.
The table below records the earlier audit.

| Verbs | Audience | Verdict | Fix |
|---|---|---|---|
| `replay.record`, `replay.stop`, `replay.cancel`, `replay.drive`, `replay.fork`, `replay.verify`, `replay.inspect`, `replay.list`, `replay.status` | Operator | A tape is the whole authority: its tail hash, authority entries and poses differ with withheld rows (baseline: `replay.stop`, `replay.inspect` and `replay.verify` differed between every pair), and `drive` and `fork` replace the live document through the load door | Operator verbs |
| `pipeline.load` | Operator | Authors a `views.graphs` row naming a graph, shader source or package on the host's disk: the local screen's pipeline and host files, which a seat never changes | Operator verb |
| `world.transfer` | Operator | Moves any body of any instance to any destination path, which a seat's own `player.travel` (hub plan, gap 8) does for its own body under Drive and the destination's admission | Operator verb |
| `player.claim`, `player.cycle` | Local | Move the pressing device between player slots. A bound press carries the seat's own device and is ordinary play (the roster still asks Drive over the bodies it affects); typed text names the host's keyboard, so a seat's typed line is refused and only the console moves it (the fuzzer had moved a device to player 1). A peer, session, addon or world program has no device here | `Local` audience, and the handlers refuse typed text from a seat |
| `world.history`, `world.history.drag` | Anyone (seat forms checked against `control history`) | The keyframe cadence and window eviction read checkpoint and input byte counts (baseline: `row`'s keyframe ticks and a step's restored keyframe and re-simulated count differed between `empty` and `full`); whether a restore went through the load door follows the journal, which an operator's edit of a withheld row moves | Keyframes every simulated second and eviction by the window's length in ticks; the memory ceiling evicts earlier only when the window does not fit it (a resource limit outside the guarantee); a seat's seek omits the restore route; the `history.window` HUD gauge reads the window's fill, not bytes |
| `wire.errors`, `wire.ack` | Operator | The registry's one refusal counter counts every principal's refused lines, the operator's included, and the acknowledgement mode is the operator pipe's | Operator verbs |
| `world.rate` | Operator | `shed` reads a host-lifetime wall-time counter beside `host.frames`, and pause and resume schedule every seat's world | Operator verb |
| `world.instance.start`, `world.instance.stop`, `world.instance.status` | Operator | `status` prints an instance's journal length (`dirty`), which an operator's edit of a withheld row moves, beside host paths; start and stop run documents from host paths | Operator verbs |
| `world.view` | Anyone | A seat's claim is public; the `<seat>` form's clock line reads wall-time snapshot arrivals (the fixed fixture's control pair differed there) | The clock line answers the operator alone |
| `world.state`, `world.state.observe`, `world.observe`, `world.row`, `world.match`, `world.symmetry`, `world.symmetry.word`, `world.tabletop`, `world.topologies`, `world.timeline`, `world.projection`, `world.identify`, `world.hud.template`, `world.state.similar`, `world.status`, `world.budget`, `world.text`, `world.metadata`, `world.references`, `world.imports`, `world.admission`, `world.lighting`, `world.looks`, `world.curves`, `world.dynamics`, `world.contributions`, `world.kits`, `world.properties`, `world.addons` | Anyone | Read through the caller's `WorldStateReadView` (step 2); equal across every pair | None |
| `world.placements`, `world.placement.get`, `world.inhabitants`, `world.attachments`, `world.faces`, `world.portals`, `world.destinations`, `world.adjacencies`, `world.reflow.preview`, `world.reflow.status`, `world.reflow.commit`, `world.reflow.cancel` | Anyone | Read the view's placements, re-dealt for a restricted template; a restricted template carries no spatial footprint, so it never reflows | None (step 4) |
| `world.state.cell.set`, `world.state.cell.remove`, `world.state.transform`, `world.state.act`, `world.generate`, `world.row.set`, `world.row.add`, `world.row.remove`, `world.row.step`, `world.assign`, `world.kit.default`, `world.population.defaults`, `world.population.spawn`, `player.row.set`, `player.state.cell.set`, `player.state.cell.toggle`, `creation.sculpt`, `creation.shape`, `pipeline.load`, `pipeline.commit` | Anyone | Answer the write door's verdict (step 3). An absent key answers one text whatever any row interns (`StateArena.MissingCellReason`) | None (step 3) |
| `world.grant`, `world.grants`, `world.revoke`, `world.why`, `world.grant.set`, `world.grant.remove`, `world.group.*`, `world.groups`, `world.ownership.*`, `world.instance.seats`, `world.transfer`, `world.links` | Anyone | Grant and instance tables, no state rows; equal across every pair | None |
| `world.peers` | Operator | Live population membership (which bodies arrived, from which authority, and when they leave), other connections' endpoints and identities, and the door's refusal counts: the host's, with no recipient view to derive them from | Operator verb, off the silo's remote surface |
| `body.*`, `player.*` controls and read-backs (`body.where`, `body.state`, `body.targets`), `world.players`, `world.population`, `world.parked`, `world.gravity` | Anyone | Bodies, not rows: body disclosure is the open item below (`WorldInterestFrame.Project`, A16); no state row reaches them. Their server queries ask as the caller: `IServerLink.Query` takes the principal and the trusted composer (`WorldServer.Answer`) is internal, so a session the query door refuses is refused here too | Body disclosure step |
| `identity.*`, `chat.*` | Anyone | The caller's own identity documents, authorized per seat (`TryAuthorizedIdentity`); a whisper's inbox rows are what the deduction fixture exercises | None |
| `help`, `console`, `run`, `world.affordances`, `world.refusals`, `world.extensions`, `world.extensions.catalog`, `world.devices`, `world.device-profiles`, `world.input-holds`, `world.watch`, `world.flag`, `forge.*`, `machine.default`, `update.*`, `storage.*`, `probe.*`, `backend` | Anyone or Local | Registry, catalogue, host configuration or the caller's own session; no state rows. `run` submits an authored command's lines under the caller's principal, so each line meets its own verb's audience | None |
| `world.fps`, `world.target`, `world.cadence`, `world.residency`, `world.host`, `world.shaders.status`, `world.shaders.reload` | Anyone | Wall time or machine resources, outside the guarantee | None |
| Render, view and audio levers and read-backs (`world.ao` … `world.upscale-sharpness`, `view.*`, `world.view.*`, `world.compare`, `world.screenshot`, `world.debug-view`, `world.screens`, `world.machines`, `world.nesting`, `world.view-refresh`, `screen.*`, `machine.state`, `machine.content`, `machine.operation`, `machine.swap`, `world.cameras`, `world.sdf.*`, `world.slice`, `world.slice.save`, `world.speakers`, `audio.*`, `speaker.state`, `voice.*`, `music.state`, `instrument.state`, `world.volume`, `world.theme`, `world.hud`, `world.binding-bar`, `world.captures`, `world.control`, `world.wait`) | Anyone | The local screen and speakers, which draw the operator's view until [a local screen draws as its seats](#a-local-screen-draws-as-its-seats); a non-local ingress reaching them is the same open question as the local mirror | None in this audit |

`CommandAudience.Anyone` carries the obligation in its documentation:
an answer to a recipient derives only from that recipient's view. What enforces
it for a new verb is the audit's fixture and the fuzzer drawing every verb the
registry lets anyone run, not the compiler; D0b1's `OperatorContext` and
DISC001 are the structural check that makes the authority unreachable from a
non-operator handler, and required audiences are its first piece.

## The decisions

The guarantee and the decisions built so far are recorded in
[the disclosure decisions](../decisions/state-and-language.md#disclosure):
one capability, the recipient's view; a recipient is anyone the authority is
not, with a local screen drawing as its seats; a writer that cannot read a row
whole cannot write it; the derived write footprint; bound-write validation;
validation partitions; the physical layout following the hidden policy; and a
delta as a difference of views, owned by the stream. This plan holds the open
decisions (3a and 6) and the steps that build them.

### A local screen draws as its seats

The owner ruled that a local screen draws as the recipient its seats are, with
the operator keeping the full view
([decision](../decisions/state-and-language.md#a-recipient-is-anyone-the-authority-is-not)).
The boot client draws the operator's view today, so a player alone at a local
game station sees every Crazy Eights hand face up, the computers' included.
The step: the boot client's placements go through
`WorldStateDisclosure.PlacementProjection` (the view's `Placements` once step
6 lands) for the recipient its local seats are, and the operator's view stays
the operator's. Check: with one local seat at a Crazy Eights station, the
screen shows backs for every hand but that seat's, and the operator's view
still shows every hand. The ruling names the one-seat case; how a screen
shared by several local seats draws waits on the owner
([for the owner](owner.md)).

### 3a. A declaration is judged inside a scope its declarer reads whole

This decision is a design; its implementation remains open. The rd2-review
adversarial review is answered below (H1–H6, M1–M8 and L1–L7). The revised
security closure is static; executed reads never remove a security check. It answers the
question [the write-door decision](../decisions/state-and-language.md#a-writer-that-cannot-read-a-row-whole-cannot-write-it)
(decision 3) closed without settling. The write door refuses every
recipient's declaration of a new state row (`WorldRecipientView.Admits` refuses
a name no row holds, and the write door says "a
recipient replaces a row it reads whole and adds none"), because a door that
admits a free name and refuses a name a withheld row holds tells the submitter
whether a hidden row exists. The refusal costs a capability: a principal who is
not the operator cannot add state to a world. Players and guest authors
extending a shared world, an addon keeping rows of its own, a couch player
building in their own world and
[in-world editing](editor.md#editing-on-an-in-world-screen) all need it in a form that
discloses nothing. A review of the write door raised four findings and one
question about who the operator is; they are answered here because they share
its cause. The subsequent eight-finding review is answered under
[the structural write footprint](#the-structural-write-footprint). That design
replaces the enumerated admission footprint for existing writes too; a
writable scope is one bounded use of the same transaction, not a second
write implementation.

**What must be decided.** How a principal who is not the operator declares
state rows so that no verdict, refusal text, outcome code, version, tick or
byte count it is shown differs between a world that holds a row withheld from
it and the same world without that row; how the rows it declares are disclosed
to others, bounded, persisted and carried across an author's edit; and who the
operator is.

**What exists**, read from the code:

- **A declaration is a full install.** A row that changes the catalog is
  `WorldInstallKind.Full` (`WorldDocument.InstallKindOf`): the whole document is
  validated and every rule compiled (`WorldDocument.TryValidateMutationCandidate`
  calls `WorldDefinitionValidator.TryValidateLocally`), and the arena is
  installed whole (`WorldServer.SyncArena`: "Any other document is installed
  whole"). Every one of those stages reads the whole document, and its refusal
  reaches the submitter through the ordinary completion.
- **The section's ceilings are shared.** `StateCapacity.MaxRows`,
  `StateCapacity.MaxCellKeys` (the one key table, `StateArena.Keys`) and
  `ArenaCapacity.MaxBytes` are counted over every row, hidden ones included. A
  recipient's view carries no reservation for a row that can withhold
  (`WorldStateDisclosure.WithoutStorageMetadata`), so the room left under a
  ceiling is not something any recipient is delivered.
- **The replica tier is delivered every row's declaration.**
  `WorldStateDisclosure.DiscloseRow` keeps a withheld row and removes its cells.
  Below `WorldDisclosureTier.Replica` a recipient is delivered no declaration,
  and the write door is the same for every tier (`WorldServer.WriteView`), so
  the door may not answer from declarations either.
- **A namespace no author can spell exists, at compose time.** An import's
  alias composes a fragment as `<alias>$<name>` (`WorldModuleNamespace`,
  `GeneratedName.Qualify`), every name site the schema holds is listed once
  (`WorldNameRegistry`), and a fragment's names are private unless exported
  (`WorldModuleExports`). `GeneratedName.Joiner` appears in no name an author
  writes.
- **A host-authored slot a guest fills exists, for placements.** A placement's
  `WorldPlacementContribution` is a slot whose frame and lifecycle the host
  authors and whose creation a partner supplies through ordinary mutations; the
  server stamps `WorldPlacementContribution.Contributor` from the acting
  principal and refuses a submission that names it.
- **A grant that confers a row not yet declared exists.**
  `GrantSubjectKind.Creation` and `GrantSubjectKind.Placement` admit one row
  apiece, as an alternative to the section hold, and are shape-checked rather
  than bound-checked "because authoring a row that does not exist yet is what
  the grant confers". `GrantSubjectKind.State` names one existing row.
- **A document its owner declares rows in exists.** A character is an owned
  world (`WorldOwnedWorlds`); `ChatCommandModule` declares rows on the acting
  player's own identity document, validated alone, under generated names
  (`WorldIdentityRows`).
- **The operator was a principal kind in this audit.** D1 replaces that
  console-or-world shortcut with `WorldGrants.IsOperator`, shared by command
  admission and recipient views. On a silo the console remains the machine's
  standard input; an admitted peer can separately hold Operate.
- **Saved rows reach a changed source by declaration.** A durable image's rows
  load through `StateArena.TryValidateLoad`, which drops a row the current
  catalog does not declare
  ([the restore ladder](hub-and-saves.md#the-restore-ladder)); a row declared at
  run time is in no source, so it would not survive the author's next edit.

**The channels.** Each is a way a declaration's outcome reads something its
declarer cannot, or a way a declared row harms the world that took it. An
option is weighed by which it closes by construction.

| | Channel | Where it reads outside the declarer's view |
|---|---|---|
| R1 | Name collision | The catalog refuses a duplicate row, pool or family name, so a door that admits free names answers "free" or "taken" for a hidden one |
| R2 | A name the declaration spells | A token domain, a live audience, a derived board's rows, a phase protocol, a vector space, an enum or a generator resolves or fails against declarations the declarer may not hold |
| R3 | Shared ceilings | Rows, keys, arena bytes and vector bytes left are a function of every row's reservation |
| R4 | Whole-document checks | Validation and rule compilation run over everything on a full install, so any check a new row can fail or move (a price against the tick's rule budget, a relation, a binding) answers from the whole document |
| R5 | Entanglement | A guest row keyed over an author's row joins that row's write footprint (`StateCatalog.DependentRows`): the author's rule can no longer remove a key the guest row holds, and another recipient's write to the author's row is refused while the guest row is withheld from it |
| R6 | Capture and squatting | A guest takes a name the author's next edit declares, and the image's saved cells then load into the author's new row (an inference from the ladder's rule that a declared row keeps its saved cells); a guest row with `WorldStateRow.GatesDrive` can gate a body's input |
| R7 | Work | Each declaration costs a full install of the host world, whoever submits it |
| R8 | Persistence | A declared row is dropped at the first source change, or kept by a path that reads the old document |

**Options.**

| Option | Evidence | Closes | Leaves open, or fails at |
|---|---|---|---|
| a. Flat names, admitted when free | Simple; what a seat's seeded `Edit all` would give | Nothing | Every channel; R1 is the leak the write door refuses declarations to close |
| b. Flat names, admitted only for a principal delivered declarations (a replica reader learns nothing from a collision) | Cheapest way back; collisions are a function of what the replica tier holds | R1 and R2 at the replica tier | The door reads the delivery ceiling again, which the write door was just made not to do; R3 leaks at every tier (reservations and the key table are never delivered); R4 to R8 untouched |
| c. Server-minted row identities (the guest never names a row) | Closes naming outright | R1, R6's squatting | A shared counter counts other principals' declarations, so it must be per principal, which is a namespace with unreadable names; an addon cannot find its rows after a restart without a name map; R2 to R5, R7, R8 untouched |
| d. A writable scope: an author-declared namespace in the host's state section, closed under its own names, with a reserved quota, shared or private writer partitions carrying stamped row policies | Reuses `WorldNameRegistry` and contributor stamping; structural membership avoids import-name collisions, and the validator keeps each writable partition readable whole to its writer | R1, R2, R5, R6 by closure; R3 by reservation; R4 and R7 once a scope row installs without a full install; R8 through the image ladder | Programs: a scope holds rows, never rules (decision 3 stands). Scale: scopes share one catalog and one arena, so they are few. A scope's rows are declared to every replica reader, as every row is |
| e. An overlay document per principal, composed into the host under an alias | Reuses the import machinery whole; the overlay file is the persistence | As d, with R8 by the file | Composition runs at load, so a live edit is a recomposition and a full install of the host (R7 stays); every principal's overlay enters the host's catalog, so it does not scale past d; a second persistence beside the image |
| f. A world the declarer operates: the guest's state lives in a document it owns, mounted in the shared world through a portal, a screen or the cross-document write-back door | [The world model](../architecture/worlds.md#the-idea-in-plain-terms): "A character is a world"; [the hub plan](hub-and-saves.md#durable-images) gives a `user` or `group` scoped place an image of its own; the only form in which a guest authors rules | Every channel, since the declaration is validated against the guest's own document | Nothing of the guest's is in the host's arena: the host's rules and bindings reach it only across a seam (a claim, a write-back grant, a face) |
| g. An operator grant: the world names who operates it | The reviewed finding that a hosted world's owner and a couch seat in its own world are refused as strangers | Every channel for its holder, who reads the document whole, so nothing is withheld from it | It is not a way for a stranger to declare; it decides who is not one |

**Favoured: g, d and f together, as one rule.** A declaration is validated
against a universe its declarer reads whole, and there are exactly three:

1. **The document, for the world's operator** (g). Nothing is withheld from the
   operator, so its declarations stay as they are. What changes is who it is.
2. **A writable partition of a scope, for its admitted recipient** (d). The
   in-world form: rows that live in the host's tick, are delivered by its sinks
   and are bound by its HUD and placements.
3. **A world of its own, for everything else** (f). A house, a guild hall or a
   table with house rules has a program and an owner, and at an MMO's
   population no one zone's catalog holds every visitor's rows; the model
   already makes each of them a world, and nothing in this design is needed to
   declare a row in a world one operates.

Options a, b, c and e are rejected for the reasons in the table. **The
strongest case against** is that d adds a mechanism where f alone would do:
every channel is closed by construction in a world the guest owns, and the
writable scope must close each one by rule. The answer is that f cannot
put a row in the host's own arena, which is what an addon's rows, a co-built
exhibit's counters and a visitor's note on a shared board are, and that
without d the capability the fix removed stays removed. d is kept small so
that its closure is checkable: rows only, plain storage only, author-selected policy templates and
reserved storage per independently writable partition.

**The rulings it rests on** ([AGENTS.md](../../AGENTS.md)): "Authors rule" (who
may add to a world is the author's declaration, with a neutral default of
nobody); "Unreached is not unwanted" (the capability returns rather than being
deleted); "The proper fix is always preferred" (the scope closes the class
instead of gating the old door by tier); the purpose statement's weighing rule
(at the scale of a world per zone, a per-player row belongs to the player's
world); and the generic-engine ruling (a scope is a mechanism, and housing or a
guestbook is `.puck` data that uses it).

**The scope invariant.** A recipient's declaration is decided by its submission,
the scope's author-declared contract and the partition it is entitled to read
whole. A shared scope is one partition; a private-input scope has one reserved
partition per admitted writer. No other partition's occupancy, keys or cells
participate in this decision. **The one door:** the restricted preparation
transaction below, with scope-local handles and a declarations-only type;
only its successful prepared result can install. **Where it stops:** replicas
receive row declarations, so this hides cell contents and membership, not row
declarations from replicas. Below Replica, a scope grant delivers only the
contract and the writer's entitled partition. It does not upgrade the general
read tier. Host resource failure and dishonest trusted primitives remain
outside the guarantee; authored quotas and key exhaustion are inside it.

**Puck builds:**

- **The operator is whoever holds `Operate` over the world.** Add
  an `Operate` member to `WorldCapability`, valid only over `all`, nonexclusive, without a
  budget, consent, ceiling or kind mask, and without an addon ABI bit. Console
  and the world's own program hold it structurally. All other holders use
  the live grant table, including group membership and peer/session generation.
  Addons cannot hold it, directly or through a group. One `WorldGrants`
  operator predicate replaces the retired kind-based authority shortcuts, the
  kind-based arm of `HoldsForAdministration`, and the program-section refusal.
  A Peer operator can administer grants and author programs; an ordinary seat
  retains its own-body consent operation but gains no administration power.
  Operator authority is checked at application, never cached in a handle.
  `Operate` supplies full world administration/read/write authority; it never
  supplies Host authority. The predicate reads explicit Operate holds and
  role-qualified group holds directly, without calling a generic `Allows`
  method that calls the predicate again. Boot and admission install Operate rows
  first, then the remaining rows, refusing only each bad row loudly. Rebuilds
  validate the complete transition before changing live state. Ordinary seat seed grants must gain
  the explicit dispatch masks/budgets required of recipients, using the
  existing grant/budget machinery; no kind-based unmetered fallback survives.
  Explicit rows of revocable operators and groups carry those payloads too;
  their validity cannot depend on who temporarily holds Operate. Camera-body
  Drive uses the local-seat seed budget. Exclusive reservations bind every actor,
  and explicit operator payloads resolve against their deciding rows.
  D1 keeps ordinary seat controls and own-body consent working and exercises
  admission-template ordering and operator revocation with bound handles.
  A couch world's author may grant `seat1 operate all` explicitly.
  An admission template may grant it only at Replica on a single-subject
  `SignsDirectly` or exact-subject `OAuth` row. `Vouches`, all
  `FederatedAuthority` rows (including a named namespace), wildcard subjects
  and wildcard domains cannot mint it. A namespace is not one subject.
  Grant validation and live admission share this restriction. Live Operate
  grants and role-qualified group membership also require a remote holder's
  Replica entitlement; reject an ineligible effective holder rather than
  storing an inert operator grant or silently raising its admitted tier.
- **Every route to operator authority requires an operator (H6, M1).** Direct
  grant/revoke of `Operate`, every mutation of the grants section, and every
  group operation that can change an effective operator set require the
  predicate at the start of the transaction. This includes forming, joining,
  renaming, replacing or deleting an operator-holding group, changing its
  roles or membership source, and changing a group-kind definition that governs
  it. Resolve the before and proposed group/grant graphs together; dependencies
  of operator membership are operator-owned, including any state row feeding
  membership. Refuse a mutable non-operator membership source when installing
  an operator grant. This closes escalation through default seat Mutate/groups.
  Check the final candidate against the actor's pre-batch authority, so creating
  a group and granting it in either order cannot evade the check. A grant acquired in the batch
  cannot authorize that batch. Narrow delegated non-Operate grant/revoke still
  uses the existing administered-capability ceiling; grants-section replacement
  is never that delegation path. `Operate` alone authorizes program editing;
  possession of Mutate/rules without it does not. Revocation cuts all these
  routes, including a previously bound peer session, on its next check.
  The enforcing home is `WorldGrants`' effective-authority transition admission,
  used by direct administration, group operations and document composition,
  not three copies of the predicate. Only that admission can mint the prepared
  authority transition consumed by grant/group installation; raw table writes
  are private to it. This makes a new caller unable to omit the check. D1
  lands all of these together.
  Operator grant/revocation changes the disclosure image at the ordered tick.
  The existing delivery cursor reseeds there; a revoked operator's knowledge
  cannot be erased, so the paired guarantee starts from the revocation tick
  with equal prior disclosed history (L3).
- **The host's verbs are a separate audience.** `CommandAudience.Operator`
  admits whoever operates the addressed world. A new `Host` audience admits
  `PrincipalKind.Console` alone, for a verb that touches the machine: a host
  path, another connection's endpoint or verified identity, a wall-clock or
  resource reading, a process or an instance's lifetime. Each verb the audit
  table above lists as an operator's is assigned one of the two by that test.
  `world.peers` is the operator's and prints arrivals, the population and the
  door's refusal counts; its endpoint and verified-identity fields print for the
  host alone, as a recipient's `world.status` omits the journal. The silo's
  remote door (`SiloControlSessionHost`) admits its explicit list as now, and
  every operator verb for a session whose principal holds `Operate`; it never
  admits a host verb. [Decision 6](#6-the-compiler-holds-the-line)'s operator
  context is minted for the operator predicate, not for the console kind.
- **A writable scope is declared in the state section (M2, L7).** Call the
  authored list `writeScopes`, its grant subject `scope:<id>` and its row
  membership a structural `scope` field. Do not overload placement
  contributions or infer membership from a dollar-prefixed name. Identity is
  `(qualified scope id, writer partition, leaf)`; an ordinary row belongs to
  neither a scope nor a partition. Module qualification resolves the scope
  id once using `WorldModuleNamespace`; it does not parse a composite row name.
  Scope ids may not be import aliases, generated heads, or existing row, pool,
  family or set names. The proposed `.puck` spelling is a `scope plaza { ... }`
  block under state, containing its contract and leaf rows; an imported scope
  is selected with the ordinary qualified module reference. No author writes
  `$`. D4 adds parser, serializer and import round-trip cases before opening
  this spelling to recipients.
- **Rows are plain storage with an author-selected policy template (H5).**
  The generated-model allowlist admits name, scope membership, kind (`Int`,
  `Fixed`, `Bool`, `Text`), value/cells, capacity, bounds, overflow, eviction
  and a token domain in the same writable partition. No per-cell policy,
  program, draw, lattice, board, vector, drive gate or value-over-time trait.
  The server stamps membership, contributor identity and visibility; the
  submitted payload cannot supply any of them. The scope chooses shared
  readers or a row template such as `readers [$contributor]` plus an authored
  collector. That template is resolved into the ordinary row policy, so
  `WorldStateDisclosure` remains the one disclosure predicate. The collector
  reads a total export, never constrains a writer's next edit.
  A private scope's leaf is namespaced by a durable verified identity, not
  `Principal.Peer`'s connection generation. Remote identities use the verified
  issuer/domain and exact subject; local seats use world identity and seat id;
  addons use their installed module identity. A session without such a binding
  gets no durable private partition. The ingress stamps this identity, as
  `WorldPlacementContribution.Contributor` is stamped, and reconnect proves the
  same binding. An alias, payload principal or claimed subject cannot select
  another writer's partition.
  The author reserves a bounded number of writer slots, each with its row,
  cell and key budget. Slot assignment is an explicit admission operation;
  slot availability is public contract metadata, independent of private row
  occupancy. A writer's reserved slot cannot be consumed by another writer.
  Removing a private row does not free a writer slot; retiring an identity is
  an operator operation with the authored retention policy. R1's sealed bid
  is now one leaf in the bidder's partition, readable by that bidder and the
  authority collector, not by every bidder. A trade offer and private request
  slot use the same mechanism. No per-player scope catalog is required.
- **A scope is closed in both directions.** Every name site
  `WorldNameRegistry` lists in a submitted row names a row of the same scope or
  the submission is refused, as a function of the submission alone. No rule,
  interaction, search job, set, family or zone outside the scope may name a row
  inside it (a validator refusal the author sees), so no program's price or
  footprint moves when a guest declares, reshapes or removes. Outside consumers
  may use a scope export only through an author-declared, total binding: the
  binding supplies its missing/incompatible-value behavior and cannot constrain
  the scope's next edit. A strict binding or relation across the boundary is
  refused when the operator installs it. Otherwise a hidden outside consumer
  could veto a scope removal, defeating R4 and R5. The static declaration security closure below enforces this boundary;
  an executed read trace can add checks but cannot prove an omitted edge safe.
  A rule may consume a total scope export, priced against the scope's reserved
  quota, through a fixed interface that returns absence for missing or
  incompatible rows. It may not bind directly to a guest row's changing
  declaration. This is how an authority's collecting rule serves a lower-tier
  inbox without gaining a veto over its sender's writes; compilation reads the
  export contract, not current scope members. D4 builds that generic export
  seam and D6 wires the authored collecting program.
- **The quota reserves actual runtime storage (H4, L4).** Authors state rows,
  capacity per row, maximum text/key length and distinct keys (and writer slots
  for private input); the engine derives bytes and reports them in
  `world.budget`. Reserve the sum before boot against `StateCapacity.MaxRows`,
  `StateCapacity.MaxCellKeys` and `ArenaCapacity.MaxBytes`. Every writable
  partition has its own key intern table and byte account. The same spelling
  in a hidden outside row never saves a partition a key or changes its cost.
  Key identity includes the partition; a bare index cannot address another
  partition's table. Total exports translate names at the export boundary
  without interning them into a recipient's reservation.
  Non-scope rules, draws and authored growth are capped at the world ceiling
  minus all reservations on every runtime allocation, not only at boot.
  Rows allocate at declared capacity, including text's maximum length.
  Retired names and tombstones remain charged until deterministic compaction;
  declare/remove churn cannot reuse a quota while retaining its storage.
- **The door's order (L1).** Resolve the requested scope contract and the
  caller's grant/policy as one admission operation, with the same neutral
  refusal for absent, withheld and ungranted scopes. Only then return the
  contract and partition-local handles. A `scope:<id>` grant authorizes the
  allowed state mutation kinds within that partition, under the existing
  `WorldMutationBudgetMeter`. It is neither a whole-section Mutate hold nor
  general Observe. Shape, closure, quotas and collisions use only these
  handles, so precise errors may name only the admitted partition's remainder.
  Reshape and remove use the same door as declare and value writes.
- **The install preserves identities (M4).** Reserve a fixed ordinal region
  per writable partition after the authored catalog. Empty slots and removed
  rows are tombstones, charged to the reservation; live authored ordinals
  never shift. A replacement increments the slot generation, invalidating
  bound addon `StateHandle`s and queued reads before reuse. Compaction is
  deterministic at a transaction boundary and local to a partition: reclaim
  unreachable key names, retain live row ordinals, remap keys in that
  partition's cells, and invalidate its bound handles by generation. A full
  rebuild may remap rows only while recompiling all ordinal-bearing programs
  and reseeding replica cursors. The reservation counts against MaxRows even
  when empty. The prepared successor catalog and arena install are proportional
  to the changed partition; no outside rule compilation or validation occurs.
- **Disclosure to others (L5).** Replica readers receive declarations; row
  cells follow the stamped policy. `Omit` hides membership; `Count` and
  `Placeholder` deliberately change the excluded reader's image when counts
  change. Do not claim every withheld image is constant. Below Replica the
  scoped read door exposes only the entitled partition. Widening a scope's
  policy publishes existing rows and cells on the ordinary cursor transition;
  narrowing it cannot erase past knowledge.
- **Every rebuild preserves eligible scope state (M3).** Restart, reload,
  reset, load and source replacement all re-offer installed or saved scope
  declarations to the same typed checker against the new source contract,
  then restore cells in stable saved order. `WorldReloadDelta` cannot discard
  these rows merely because they are absent from compiled source. Shrinking a
  quota, removing a scope or changing its policy/allowlist drops incompatible
  rows deterministically and reports names only to the operator. Reset resets
  values according to the current contract while preserving eligible scope
  declarations; an operator's explicit scope purge removes them. Restored
  contributor stamps are trusted only from authenticated authority storage,
  never from recipient mutation payloads. Namespace isolation prevents R6
  squatting over an ordinary authored row.
- **One refusal that does not mislead.** The recipient's text becomes
  `'<name>' is not writable by <principal>` and the code
  `world.mutation.unwritable`, the same for a withheld row, an absent one, a
  name outside every scope and a program section. The precise cause is printed
  where it leaks nothing: to the operator's log for each refused recipient
  write, by `puck lint` and `puck compile --validate` over a document its
  author holds, and at an addon's mount, when its manifest requests a row the
  document does not declare.
- **A whole-document guard is a read of the document the proposer holds.** A
  batch's expected-definition guard, with a null, empty or nonempty state-row
  selection, is answered through the proposer's read
  door, not the policy-tier write view: a proposer the read door hands a replica
  document is compared against that document's fingerprint
  (`WorldDefinitionFingerprint.Compute`), and one it hands no document is refused
  by shape. A selection limits only state rows; it does not turn this into a
  named-input guard. The refusal then depends on the
  proposer's own tier and Observe grant, which are equal in both worlds of a
  pair, and never on what the document declares.
- **An addon binds by name.** `WorldAddonRuntime`'s cell bind records names and
  answers from the payload alone; the write answers per cell. A hidden or absent
  subject answers `AddonVerdict.NoSuchSubject` on a read and on a write, and
  `AddonVerdict.NotDisclosed` is deleted.

#### The structural write footprint

**Evidence and status.** The eight findings below were checked by reopening
their cited source, including the bodies of the collectors, compiler,
validators and handlers. They are source findings, not executed reproductions.
The read-door change's policy-only `WorldServer.WriteView` and caller-stamped
`IServerLink.Query` remain useful; neither restricts what a later composer or
validator reads. `WorldDocument.TryPrepareMutation` already separates refusable
preparation from the install (`WorldDocument.CommitInstall`), and `WorldPreparedMutation` already carries
prepared resources. Extend those mechanisms; do not add a parallel composer,
transform interpreter, journal or commit protocol.

**Options and ruling.** This is the design's choice, not a new owner ruling.
It follows the owner's proper-fix, one-implementation and change-proportional
work rulings, and the hazards page's preference for a type over a convention.

| Option | Evidence and cost | Attacks closed; failure |
|---|---|---|
| Add the missing fields to the collector | `WorldStateDocumentValues` deliberately walks `IDocumentStateValue`; other references have other representations | Closes named examples only. A new string, AST operand or reverse relation repeats findings 1–4 |
| Generate a reference list from the schema | `WorldNameRegistry` and `WorldDocumentWalker` already describe syntax | Useful for names and fuzz inputs, not proof of semantic reads: negative lookup, enumeration, computed addresses, implicit property names and validator branches need no reference-valued field |
| Validate a redacted copy, then commit against the authority | Existing view supplies a projection; costs a copy and a second validation | Hides reads but can accept an invalid domain removal. The later true refusal or missing public effect is still an oracle |
| Run the real preparation against a restricted access interface, with dependencies recorded by those accesses | Reuses preparation, arena transactions and the compiler; requires their read interfaces to change | Closes unlisted reads, failed resolution and reverse validation reads. Needs a complete invalidation relation and a non-refusing install; chosen |
| Give every writer its own world | The existing world model gives a complete independent validation universe | Best for a character, house or guest program. Does not provide rows in the host's tick; retained alongside writable scopes |

**Invariant.** Fix the acting principal, its grants and permitted declaration
universe, the submission sequence and ticks, and everything it may read under
the author's policy. Changing withheld cells, including their presence, must
change neither a recipient write's full transcript nor its permitted effects.
Every value that preparation uses to choose a branch, destination, diagnostic,
guard or result comes through the restricted transaction. A read it cannot
serve stops preparation before returning a value. Successful preparation proves
the *authority's* candidate valid; it does not prove a projected substitute valid.
Only that successful preparation can produce an installable result.

**Declaration existence is a separate boundary.** Recording a forbidden read
is insufficient when the *existence of the check* is secret: a hidden inverse
board can make a public token edit fail even if no hidden cell is returned.
General document writes therefore require an entitlement to the replica
declaration universe, checked from the ingress's tier and current observation
grant before any document lookup. Every lower-tier or non-observing caller is
refused that form alike, whether a hidden dependent exists or not. Its granted
scope writes remain available: its granted partition is readable whole, its
contract and reservation are explicitly disclosed, and no outside check may veto
it. An addon uses such a scope for its rows; it is not silently promoted to
replica. This revises the earlier policy-only door for arbitrary lower-tier
writes. It preserves useful low-tier input through authored inbox scopes and
closes the open declaration-existence oracle rather than describing it as
cell secrecy. D6 migrates the debug world's affected inputs and addon bindings before
D0c removes their former general-write routes. A full replica's withheld row *declarations* already differ
when one is absent; that pair is not indistinguishable at its read door.
Direct probes of an unavailable row still use the same refusal as an absent
row. A row whose declaration must be secret belongs to a separate world.

**Ingress tiers (H5).** Local seat consoles and schedules acting as a seat use
that seat's Replica entitlement while Observe holds; a schedule never becomes
the operator merely because it runs locally. A local MCP control session is
host Console; remote MCP/control is its verified peer at the admission row's
tier (Presentation by default), with no Console impersonation. Joined player
sessions inherit their admitted tier. Mounted addons have no Replica
entitlement by default and write through granted scopes. D6 migrates the
granaries feed and public-scoreboard addon bindings to shared/public writable
partitions and the auction's sealed inbox to private per-writer rows. Authored
collectors consume total exports. D6 lands those input migrations through the completed restricted substrate
before D0c switches the remaining general-write routes and refuses lower-tier
general writes by form. The migration and its protected scoped door are one
change; no input loses its only route between steps.

**The one enforcing door.** Make `WorldDocument.TryPrepareMutation` the sole
recipient preparation entry, including the present state-command fast path,
typed addon writes and detached batch composition. Its ingress is stamped by
the existing ordered domain. It opens a bounded transaction (working name
`WorldWriteTransaction`), whose private completion is the only mint for a
recipient `WorldPreparedMutation`. An installer accepts that prepared result,
not a raw mutation, definition or caller-supplied success flag. Authority
preparation uses the same algorithms with an authority access implementation.
The scope checker is a schema concern invoked inside this door, not another
admission door that can install independently.

**Declarations have a different type (H3).** Preparation receives a new
declarations-only carrier, not a redacted `WorldDefinition`. Its row descriptors
contain shape, policy and symbolic bindings, never cells, seeds, key tables,
resolved values or lazy getters. Declaration lookups themselves require the
caller's declaration entitlement. Proposed payload values are transaction
inputs, not authority seeds. `TryCompose`, candidate validation, input,
envelope, population, solids, addon and machine preparers all consume this
carrier plus the restricted operations they need. Remove `MaterializeArena`
from the write path, including retry and detached composition. Full exports
stay at explicit authority snapshot/persistence boundaries. The prepared
result may retain admitted products, never a callback into a raw authority.
Build-negative fixtures must show that a preparer's parameters, reachable
fields, constructors, callbacks and generic constraints cannot carry a
`WorldDefinition` with state cells or seeds. Merely clearing cells in a
mutable `WorldDefinition` does not meet this requirement.

The transaction exposes document and arena **operations**, not the backing
objects. Looking up a row by name or ordinal, reading its kind, policy, members,
order, count, key membership, clocks or resolved values, looking up an absent
name, and enumerating a section all go through it. Write acquisition does too.
Its restricted row handles cannot reveal a raw `WorldStateRow.Cells`, catalog,
key table, mutable span or `StateArena`; a borrowed cell span exists only after
whole-row admission and cannot outlive preparation. `IStateReader.Arena` is
therefore not the interface for recipient evaluation. Narrow the common reader
used by the existing kernels and compiler so both authority and recipient
access implement it; do not write recipient-only kernels. A bound
`IDocumentStateValue` must resolve through the transaction, never retain the
live binder's authority closure. Serializers and fingerprints receive admitted
materialized values or a read-view image, not a lazy authority-bound object.

Before returning a state row, the access implementation applies the existing
whole-row policy, including declared cell-policy capacity and containing zones.
An absent or withheld row returns the same **unavailable** failure. It is not
an empty row, zero, a successful `Try` result or an ordinary parse error.
Failure is sticky in the transaction: catching a compiler exception, clearing
a diagnostic list or returning `true` cannot mint a prepared result. Only the
door formats that failure, using a stable submission target or section name;
no dependency name, internal ordinal or diagnostic from a blocked read escapes.
Details for a completely admitted computation remain available to its writer.

**Static security closure; derived reads only add checks (H1).** Every
validation unit has an owning declaration and a declared input universe.
Derive that universe from declarations and compiled address/effect contracts;
computed addresses conservatively name the entire declared row/section they
can resolve. If a validator cannot bound a read, its universe is the whole
section, not its last observed inputs. A unit owning `hand` keyed over `deck`
depends on both declarations whether `hand` is empty or full. This extends
`StateCatalog.DependentRows`' static approach to bindings, boards, search,
rule pricing, placement derivation and host preparation. The compiler requires
each validator to supply its universe; there is no empty default.

Before inspecting derived read sets or cached results, a recipient write takes
the static transitive reverse closure of its changed inputs. Acquire each
unit's owner and declared inputs through the restricted transaction. An
unavailable input refuses identically whether a hidden cell exists, the last
run took a branch, or a hidden unit previously read the public input. This
mandatory set never shrinks using actual reads. Recorded reads can add checks
and maintain cache correctness; they cannot skip or narrow a security check.
A newly discovered read outside a unit's declared universe is an engine fault,
refusing the transaction before any effect, and requires widening the declared
universe. A deliberately new state-reading field therefore fails closed.
Partitioning declarations can improve this conservative cost and admission;
observing hidden values cannot. Keep `RecipientOracleLawTests` through D0c.

The validity cache separately records successful results and actual reads,
including negative lookups, enumeration, order and membership. Invalidate on
any changed input, settle derived changes to a bounded fixed point, and
replace edges only with the successful commit. New units always run. Removed
units retire their edges. No persisted fingerprint ledger is introduced.

**Every writer maintains validity at its own commit (H2).** Authority rule
firings (`RuleEvaluator.Commit`), clocks, draws, value installs, operator edits
and recipient writes share the dirty-unit maintenance boundary. Authority
writes run their dirty units with authority access before committing arena,
host participants and index together. Failure rolls the proposed transaction
back: a rule firing reports a named validation fault and does not fire; a
clock/draw advance faults its owning tick transaction; an operator install
refuses before adoption. This deliberately strengthens rule/tick semantics:
no committed invalid intermediate world is left for the next player to repair.
The fault detail is operator-only. There is no deferred authority validation
charged to a recipient and no hidden dirty-bit-based refusal at its next edit.
At each successful commit the index agrees with a full authority validation.
D0b4 exercises interleaved rule firings and player edits, as well as plain
document installs. Ordinary authored consequences of a rule remain within the
policy's permitted observations; this rule promises no hidden scheduler channel.

**Whole-world preparation reads (M5, M8).** Preparation has no raw host stores.
Each dependency below becomes a transaction operation or a declaration-only
reservation before its recipient route is enabled. This is part of the write
guarantee, not an exemption postponed to A16 (body observation itself remains
that separate work).

- the envelope's `TryFit` and `ExceedsBootDerivedFaceReservation` count restricted
  deals at declared capacity, including their maximum face demand, regardless
  of current hidden members. Public placement edits use that reservation.
- `Population.CanInstallFields` and `CanReplaceKit` use declared capacities
  for shared totals and restricted population/body reads for actual compatibility.
  A hidden-dependent compatibility check conservatively refuses by its static
  universe, never by its last read set. Author-declared public population
  facts can be read normally; the engine never silently declares them public.
- `TryBuildSolids` uses declared, admitted geometry. Restricted dealt geometry
  retains the [layout decision](../decisions/state-and-language.md#the-physical-layout-follows-the-hidden-policy)'s
  facet prohibitions; hidden occupancy cannot enter an
  otherwise public geometry budget. Adjacency checks use admitted declaration
  contracts; `AdmitsSpatial` reads only entitled geometry and reserved bounds.
- Machine state and memory bindings, addon plans and input selection
  (`Input.TryPrepareAll`) read through transaction handles. External device
  availability has a separate host failure, but a hidden memory row or private
  input selection is a semantic dependency, never disguised as host failure.
  Staged plans contain admitted values and reserved resources, not raw stores.

A restricted-deal world must still accept a public placement edit within its
declared reservation. A full-world conservative unit is an intermediate closed
substrate, not the final admission contract for that case. D0b2 partitions
binding/relation/input checks and D0b3 covers these host preparers before D0c.

**Prepare once and land what was prepared.** Parse payload-only syntax,
placeholder ids and program-kind prohibitions without a world read. Any
schema-dependent parsing (`text` versus `vector`, for example), defaulting,
classification such as `IsStateCommand`, grant-subject resolution, composition,
transform compilation, current and incoming bindings, guards, settling,
validation and all refusable resource preparation follow inside the transaction.
Batch members share one candidate and one journal; a later member sees earlier
members' changes, and each handle rechecks candidate policy. A refusal rolls
back arena and enlisted host state and publishes nothing from preparation.
Grant changes cannot authorize their own batch before installation. Future
state readers installed by an edit (bindings, knowledge, witnesses, triggers)
must acquire their sources through the restricted compile context too; checking
only values evaluated immediately would leave a delayed disclosure door.

Prepare and install occur without another mutation or tick between them in the
ordered domain. A reusable preview is only input plus read-view guards; it is
prepared anew at application. No global authority revision is returned as a
staleness oracle. Grants and policy are checked at application, including
revocation since preview. Install consumes the exact staged writes, products
and reserved resources; it neither runs a hidden validator nor calls an
unrestricted kernel again. Unexpected install failure is an engine fault, not
a hidden-dependent ordinary recipient verdict. External effects are staged as
the existing prepared addon/machine plans are, and delivered after commit.
Receipt and echo formatting is shared by state and document writes. Versions
come from the recipient's delivery cursor as before.

**Guards have an explicit read universe.** All expected-definition guards,
including `ExpectedStateRows: []`, hash the proposer's *read* view at its actual
ceiling, or refuse by shape when no replica document is available. Named input,
cell and spatial guards must likewise describe a read the proposer is entitled
to receive; a write grant never upgrades their ceiling. In a scope, a guard may
hash only the explicitly granted partition image. Engine-built batches,
including `WorldServer.Reflow` and its `ExpectedInputs`, use the same admitted
read universe; their current reference collector is not exempt (L6). State-row selections do not certify
the rest of a definition. Do not compose the whole policy-tier definition to
hash a small selection: named-input hashes traverse only selected inputs and
their admitted resolution, while whole-document hashes consume the shared
disclosed image. This preserves D3's useful whole-document guard without its
empty-selection loophole.

**Where the construction stops.** The access implementation, successful-result
mint and install primitive are trusted; a deliberate raw capture, reflection
escape or incorrect primitive remains a trust-boundary review obligation.
Move preparation algorithms behind interfaces that cannot acquire the
authority, and apply decision 6's acquisition wall to their constructors,
fields, generic constraints and callbacks. A facade whose `Arena` property
still returns the store proves nothing. Build-negative fixtures must reject
these escapes, including an `IStateReader` alias and a live-value binder.
The runtime fault marker additionally prevents an accidental swallowed failure.
Host resource exhaustion and wall time remain outside the stated guarantee;
semantic quota, rule-work or relation failures do not become resource exceptions
merely because hidden rows influence them. Scopes reserve those budgets up
front. General arena-growth work must be localized or admitted against declared
reservations before the relevant write path is enabled. Authored authority
rules can still reveal, and body/spatial observation needs the read door; a
write transaction does not fix an unrelated read handler.

**The eight findings and their witnesses.** Symbols identify the reopened
source; the candidate transcripts remain to be executed in D0a. Finding
numbers here are W1–W8 to distinguish them from rd2's F1–F4 above.

| Finding | Reopened evidence and correction | Structural closure | Harness and step-0 fuzzer witness |
|---|---|---|---|
| W1, high: references outside document-value holders | `WorldStateDocumentValues.Finder.Enter` handles `IDocumentStateValue`; `WorldDefinitionFingerprint.CollectPlacementStateInputs` adds only deal/variant rows. `WorldDefinitionValidator.ValidateProperties` looks up the property's implicit same-name row. Board, response, HUD and overlay validators also resolve names outside that collector | Every semantic lookup in the real validator or compiler goes through transaction access, regardless of the field's spelling. New delayed bindings acquire sources there too | Typed `SetProperty` and nested placement/kit/creation/HUD/camera/overlay/host edits naming public, absent and withheld rows; malformed and valid values. Compare decisions and subsequent public bindings, not only text |
| W2, high: transform indirections and failed resolution | `WorldRecipientView.AdmitsTransform` returns true on failed `RuleCompiler.TryCollectTransformRows`; `RuleCompiler.ResolveCellRef` checks kind and `DeclaresCell` before that collection succeeds. `StateTransform.Transfer.Subjects` omits its key | Resolution itself is restricted; unavailable is sticky before kind or key lookup. The compiler and kernel share that context; no preliminary collector grants permission | `$cell:`, `$zone:`, `$expr:` and computed-key forms with present/absent keys, wrong kinds and nested expressions; vary only withheld membership with declarations fixed. Generate both direct and batched forms |
| W3, high: declaration omissions | The former declaration check read domain, row readers, inverse and phase only; `ValidateDisclosureRow` reads knowledge source/mask/positions and cell readers; `ValidateWitnessRow` resolves the witness | Incoming declaration compilation, including its deferred source bindings, reads through access. Scope allowlist rejects these features from payload alone | Replace an admitted row with each knowledge, witness or per-cell-reader form. Include a public-source success control and inspect later delivery for copied values |
| W4, high: reverse dependencies | `StateCatalog` builds `DependentRows` only from `KeysOf`; `ValidateDerivedBoard` compares token/code membership and order. Its shown error names the board and codes, **not the hidden keys themselves**. The packet overstates that text claim | Reverse invalidation comes from check reads, including the owner and negative lookups. All checks that could veto the change run restricted. Lower-tier general writes refuse by shape; scope checks cannot have outside dependents | Change tokens while a fixed hidden inverse's code membership varies; remove/reshape public sources of knowledge, phase, readers and witness checks. Add absent-dependent pairs below replica, and assert public state unchanged on refusal |
| W5, high as a lower-tier oracle: empty selection | `WorldDefinitionFingerprint.Compute` filters `StateRaw.World` only; other sections remain. `DisclosedPlacements` deliberately emits one back per hidden cell under `Placeholder`. **One versus two backs is permitted disclosure to the seat in the packet, not a valid hidden-equivalent seat pair** | Every expected-definition form uses the actual read universe, never the write view. Null, empty and nonempty selection have identical ceiling admission | Recast the example as a Frames/Presentation writer not delivered those bytes; all forms refuse identically. Replica controls use their actual delivered fingerprints: equal for `Omit` hidden-only changes, different for a permitted back-count change |
| W6, medium: console pre-reads | The former `world.state.cell.set` handler branched on the row kind before submitting a write. The command now submits its raw operand for ordered compose; `WorldRowCommandModule.TryReadMutationRow` distinguishes `Withheld` from missing before admission; `WorldServer.ReadView` throws for unavailable sessions | Console submits raw edit intent; schema-dependent parsing/read-modify-write occurs inside preparation. Handler needs no write-side `ReadView` call | Multiword text, invalid vector and row set/remove/step/add through the real console for seats and session tiers, with Observe revoked too; compare synchronous reply, queued echo, outcome and stream survival |
| W7, medium: route before admission | The former dispatch path inspected the installed row before admission and emitted denials separately on its two routes | `WorldPreparedMutation.TryPrepare` now admits before classification. `WorldDocument.DenyMutation` emits the admission refusal on both routes. Classification still reads installed rows directly | Generate/upsert inside a batch also naming a placeholder, both state-only and mixed edits; same input, hidden row present/absent; compare the complete ordered transcript |
| W8, medium: adjacent read doors | `WorldPopulationCommandModule.DescribeParked` reads population/body poses and its Anyone handler ignores context; `WorldHudCommandModule.ResolveDynamicTemplate` looks up the row before checking withholding | Parked read becomes a caller-stamped query over the existing body-observation policy, counts and deadlines included. HUD validation and substitution share a restricted read operation; unavailable/absent answer alike. Decision 6 prevents a handler obtaining population/authority state directly | Parked bodies with denied Observe and differing poses/membership; HUD placeholders naming withheld/absent rows and cells. Drive actual registered handlers for all ingresses; no GPU needed |

The other W1 locations are leads, not proof that every submitted payload passes
all intervening checks. In particular, a later audience check may already
refuse a proposed knowledge copy. The design does not rely on the review's
claimed final success or exact text: D0a runs each smallest case and records
the actual first differing event, or marks the premise refuted. No quotation
from that packet is used as source truth here.

**What step 0 lacked.** Enumerating verbs is not enumerating their semantic
arguments. The current fixture contract accepts whole transform JSON strings
and a short session-action list; it does not generate every nested mutation,
declaration and guard form. D0a extends that existing harness, not a second
oracle: use the mutation/model registry and grammar to construct typed payloads,
substitute fixture-owned public/absent/withheld names at nested sites, and
compose batches of conflicting members. Name metadata guides coverage but is
not the enforcement mechanism. Cover negative lookups, enumeration, delayed
consumers and every early-error path; include a deliberately new field that
reads state without adding any collector entry. The restricted door must
catch it and the paired transcript must catch a deliberately bypassed door.
Seeds and shrinking operate on payloads chosen independently of either world.

Validate both variants before each probe and check their permitted images agree
at every compared tick; do not silently normalize allowed differences away.
Declaration-absence probes use a principal not delivered those declarations;
member probes keep declarations fixed. An authorized success control prevents
an all-refuse implementation from passing. Compare failed writes' subsequent
public reads and deliveries too. Preserve minimized witnesses as authored
fixture scripts or typed harness actions. Add socket-peer, mounted-addon and
traveller capture through step 0b before claiming those ingresses proved.

**Cost, counted rather than timed.** No per-recipient arena or full document
copy is retained. The world retains successful validation results and their
dependency edges; one in-flight edit retains its changed paths, journal entries,
admitted handles and staged products. A warmed cell write pays for the resolved
handle, live policy/grant checks, the kernel's reads/writes and invalidated
validation units. Admission is cached only within that candidate generation;
bound addon handles never cache permission. Reuse scratch and interned source
ids; do not allocate a set or closure on each scalar read.

Count accesses, denied accesses, static and derived dependency edges visited/replaced/retained, validation
units executed/reused, rows/cells copied, journal bytes, compiled rules and
allocated scratch bytes separately, in operator diagnostics only. Target work
is proportional to touched inputs and their affected checks, not total hidden
cells or recipient count. A real global invariant may cost the section; the
counter must say so. The baseline includes `MaterializeArena`'s per-edit full copy,
`ValidateStateTransaction`'s whole validation for an authority's bound value
(a recipient's is scoped to its written rows),
`AdmitsSpatial`'s global traversal and `WorldContributionState.Declare`'s
placement scan (M6). Each is counted explicitly, then routed to partitioned
validation or declared reservations; no timing-only claim hides its work.
Static security closure visits are counted separately from executed validators;
hidden-dependent closure cannot be optimized away to meet a work target.
Cold installation builds the index once; adding a new
validator invalidates its units. D0b2–D0b4 measure sparse cell writes, HUD-bound writes, document edits,
rule firings, transforms, mixed batches and dependency fan-out at 1 and 400 unrelated rows and 1 and
1000 submitting recipients. D5 measures scoped declaration/removal against the
same growth: zero outside rows validated, zero rules compiled and zero full
arena copies. These are acceptance measurements to run during implementation,
not measurements this documentation lane claims to have made. If a kernel
cannot use the restricted reader or a validator needs a full scan, the named
step fixes that engine limit; a second evaluator or field whitelist is not its
fallback.

**Rejected and watched.**

| Approach | Verdict | Reason | What would change it |
|---|---|---|---|
| Hiding a scope's declarations from readers its policy excludes | Reject for now | A replica's row ordinals follow the authority's catalog (`WorldStateDisclosure.DisclosedFields` keeps an undisclosed field's row for that reason); omitting rows needs recipient-scoped ordinals in every delta | An authored world that needs private row names in a shared arena, rather than in a world of the declarer's own |
| A scope per principal, minted at admission | Reject | A principal token is not durable (a peer's generation changes at reconnect), and one catalog cannot hold a scope per visitor | Nothing; a per-player scope is a world the player owns |
| Rules inside a scope | Reject | Decision 3: a rule reads any row and fires as the world | Nothing; a guest's program runs in a world the guest operates |
| Per-writer private partitions inside one scope | Adopt (H5) | Default-tier players need sealed bids and private requests in the host tick; per-writer policies and reservations prevent cross-writer reads and quota oracles | D4–D6 prove private-policy stamping, reconnect ownership and isolated storage |
| Vector rows and value-over-time traits in a scope | Watch | Each needs a reserved share of a section-wide budget (vector bytes, per-tick work) before it can be allowlisted | An addon that needs them |
| Guards over a policy-tier image the proposer cannot receive | Reject | D3 uses actual read entitlement or the explicitly granted partition image; a write view never substitutes for a read view | An explicit authored disclosure, not another collector |

### 6. The compiler holds the line

The first draft proposed a member-level analyzer over seven terminal members.
The review showed it unsound: `server.ArenaHost.Arena`, `server.RuleHost`
through `IStateReader`, a generic constrained to `IStateReader`, and a bare
`server.ViewFor(Principal.Console)` all reach the authority without naming a
listed member, and an allowlisted member can hand a lambda to anyone. The
guard has to govern **acquisition**, with the type system, and leave the
analyzer only what it can decide soundly.

**Puck builds:**

- **The authority is `internal` to `Puck.World.Server`.** `WorldServer.Definition`,
  `Configuration`, `ExportDefinition`, `MaterializeArena`, `Arena`, `ArenaHost`,
  `RuleHost` and `Document`, and the types `WorldArenaHost` and `WorldRuleHost`
  themselves, become `internal`. IVT001 forbids every `InternalsVisibleTo`, so
  this is a wall `Puck.World`, `Puck.World.Console`, `Puck.World.Addons`,
  `Puck.World.Machines`, `Puck.World.Silo`, the extensions, the benches and the
  tests cannot cross by any spelling: not a property, not an interface
  implementation, not a captured delegate, since the capturing code would have
  to compile outside the server. A law in `Puck.World.Server.Tests` enumerates
  the server assembly's public surface by reflection and asserts that no public
  member returns or exposes `StateArena`, `IStateReader`, `IEffectHost`,
  `WorldArenaHost`, `WorldRuleHost` or `WorldDocument`, and that the only public
  members returning a `WorldDefinition` are `WorldRecipientView.Definition` and
  the operator authority below; reflection sees every public member, so this
  check is complete for the surface it describes.
- **Two public doors.** `WorldRecipientView`, minted by the server from an
  ingress-stamped carrier (`server.ViewFor(CommandContext)`,
  `ViewFor(SubmissionEnvelope)`, the session's and the addon's own) at that
  carrier's ceiling. And `WorldOperatorAuthority`, the authority's public face
  (the live definition, the export, the arena for the save, the history, the
  replay and the benches), handed out exactly twice: to whoever constructs the
  server (the composition roots, the silo grain, a test) by the factory that
  constructs it, and to an Operator-audience handler through `OperatorContext`.
- **The operator shape.** `IWorldConsoleAuthority`'s `TryResolveServer` is deleted.
  A handler registered with `CommandAudience.Operator` is built through
  an operator factory on `CommandDefinition`, whose handler delegate receives an
  `OperatorContext` carrying the `WorldOperatorAuthority`; `OperatorContext`'s
  constructor is `internal` to `Puck.Commands`, so only the registry mints one,
  and only for a verb it refuses to every principal but the console before the
  handler runs. Every other handler receives the `CommandContext` it does
  today, from which `TryResolveReadView` yields the view and `TryResolveLink`
  the submission link.
- **DISC001, what the analyzer can decide.** A type implementing
  `ICommandModule` declares no constructor parameter, field or property of type
  `WorldServer`, `WorldInstance`, `WorldOperatorAuthority`, `StateArena`,
  `IStateReader` or `WorldDefinition`; it reaches a world through
  `IWorldConsoleAuthority` and, for an operator verb, `OperatorContext` at
  dispatch. This is a syntactic rule over type declarations, decidable and
  complete for what it states; it is the rule the 47 files that take a
  `WorldServer` today violate, and it is what stops a composition root from
  wiring the authority into a module by construction, which is the lambda
  capture the review named (`WorldCaptureScheduler.cs:196`,
  `WorldSiloApplication.cs:45`). The capture scheduler and the silo's authored
  commands are operator paths and take the `WorldOperatorAuthority` instead.
- **No second predicate.** `WorldStateDisclosure`'s static `CanRead`,
  `CanReadCell`, `CanReadRow`, `WithheldFrom`, `Compose`, `Disclose`,
  `PlacementProjection`, `FieldProjection` and `ValidateBindings` are deleted
  with the class, and their bodies become the view's members. A door cannot
  re-implement the policy because nothing exports the pieces.

**What this does not do, by design.** Code inside `Puck.World.Server` is the
authority and can read anything; its sinks and codecs are kept honest by the
signature rule (a composer for a recipient takes a view) and by review. A
composition root that holds `WorldOperatorAuthority` and chooses to pass its
`Definition` into a closure for a non-operator module is writing trusted code
against the plan; DISC001 refuses the ordinary shapes of that (a module field
or parameter of the authority's types), and the rest is the review every
engine change gets.

**Why not an analyzer alone:** an analyzer rule over member references is an
invocation-symbol rule, not information flow (ENV001 is the same shape,
`src/Puck.Analyzers/EnvironmentReadAnalyzer.cs`); it cannot follow an
interface property, an inherited alias or a delegate. **Why not a separate
project alone:** a project boundary hides types, but Server's public API would
still carry the authority members, and SDK project references flow
transitively; `internal` inside the one assembly that is the authority is the
boundary the language gives, and IVT001 is what makes it hold.

## Rejected and watched

| Approach | Verdict | Reason | What would change it |
|---|---|---|---|
| Door-by-door checks (`view.Withheld`, `ReadsWholeRow` at each verb) | Reject | Two lanes, two reviews, sixteen findings; a new door owes a check it never knew about | Nothing; this plan replaces it |
| Blind writes (a pure `Set` admitted and answered `accepted`, resolved privately) | Reject | The write's public effects depend on the secret: eviction of position zero or a capacity refusal in a full row, a mixed batch's rollback, the typed completion's decision, the addon's bound write resolving the key first | Nothing; the authored inbox gives the same capability on rows the engine can reason about |
| Admit `Add`/`Remove` blind and report the true outcome | Reject | The outcome is the oracle (`(evicted 'k')`, "has no cell keyed") | Nothing |
| Renumber slots on the authority | Reject | Shuffles every later instance when a cell leaves (`WorldPlacementDeal.cs:22-28`) | Nothing |
| Store a child's position as `offsets[slot]` plus a displacement in one float | Reject | Keeping it, or subtracting the slot's offset from it, keeps the slot through the float's rounding | Nothing |
| Store a child's displacement from its slot and compose the slot's fixed-point offset in the one frame resolver | Adopt | A re-deal changes the slot alone, so a preserved transform or a lifted card discloses nothing of the authority's slot (`WorldPlacementFrameCompilation.LocalFrame`) | Nothing |
| Interactive, solid card backs with recipient-scoped ids | Reject for now | Needs opaque ids with generations and a reverse translation into authority targets; the policy only shows a back, and a visible card's own id already works | An authored game that needs an opponent to touch a face-down card |
| Per-recipient colliders for hidden children | Reject | The authority has one collider set; a hidden collider is met by every body in the room | Nothing |
| A per-recipient arena copy | Reject | Stale against a moving table; the live store is the reason `Compose` reads the arena (`WorldStateDisclosure.cs:58-60`); cost per recipient per tick | Nothing |
| One last-sent image per principal, seeded by composition | Reject | Two streams of one principal, and a read composing the view, would advance a cursor no delivery moved | Nothing |
| A member-level analyzer as the guard | Reject | Misses `ArenaHost.Arena`, `IStateReader` through `RuleHost`, generic constraints and a bare `ViewFor(Principal.Console)`; cannot follow a captured delegate | Nothing; `internal` governs acquisition and the analyzer keeps the rule it can decide |
| A separate authority project as the guard | Reject as the sole guard | SDK references flow transitively and Server's public API would still carry the members | Nothing |
| The assembly-level denied-API gate | Reject as the guard | Sees assembly references, not members | Nothing; it stays for `System.Console` and Azure |
| Making `world.identify` operator-only | Watch | Hashing the recipient's view gives a per-recipient identity, which is what the recipient was handed; operator-only is simpler | The owner wanting one QR for every seat |
| Refusing `search` jobs whose outputs are wider than their inputs | Adopt | The owner requires the transform boundary for search too; explicit rule writes remain authored reveals | Nothing |
| A separate body-disclosure view (`WorldInterestFrame.Project`, `WorldSinkDisclosure`) folded into the recipient view | Adopt as its own step | Body redaction is the same shape (a per-sink policy applied at the hub) and the natural second occupant of the view; out of scope here so the state fix lands alone. Both conditions have arrived: the view landed with step 1, and the MMO round's A16 is the body-disclosure finding ([open items](#open-items)) | Nothing |
| Isolating the arena byte ceiling per row or per audience | Watch | A resource channel outside the guarantee; the per-row `capacity` already bounds cells | An authored world where the shared ceiling is reached with hidden rows |

## The build order

Each row below is one independently landable change, with its own check.
There is only one implementation table (M7); D0b1–D0b4 own the entire acquisition
wall formerly split with step 5. The check is the **noninterference
harness** step 0 builds, and the definition of done is mechanical: the harness
is green over the four games and the fuzzer. The harness (`puck test`'s worker
hosts it, as a `DisclosureHarnessLawTests` class in `tests/Puck.World.Server.Tests`
and a `puck disclosure` verb for an author's own world) does one thing: it
boots a **pair** of worlds identical except for hidden state (the fixture
authors the difference: an extra hidden card, a bid that is present or absent,
a unit in the fog or not, a different secret value), drives the same
non-operator principal with the same inputs in both (a seat's console session,
a presentation session, a replica session, a socket peer, a mounted addon, and
later a federated traveller), and compares everything that principal receives,
byte for byte: console replies, typed mutation outcomes with their decision,
code, detail and version, query answers, every delivery with its count and
size per tick, deltas, provenance, observations, `world.placements` slots and
positions, the HUD template's answers, refusals, and the stream's lifetime
(attach, invalidation, detach). Any difference is a leak, reported by the door
that answered it (the verb, the sink, the query kind, the outcome field) with
the tick and the two bytes. Timing and resource readings are outside the
comparison, as [the guarantee](../decisions/state-and-language.md#what-is-guaranteed-and-to-whom) says.

Beside the authored scripts, an **input fuzzer** drives the same principal in
both worlds with the same seeded random sequence over everything it is granted:
every console verb and argument shape `world.affordances` publishes to it,
every mutation kind over every row and key name it can spell (keys that exist,
keys that do not, keys of other players), transforms and batches with guards,
`search` requests, session actions (join, leave, observe, revoke and regrant
through the operator in both worlds at the same tick), and addon binds and
writes. A difference the fuzzer finds is recorded as an authored script in the
fixture, so the suite only grows. Later, an extension seats AI red-team agents
as players over the same harness to generate attack inputs an enumerator would
not; the similarity search (`world.state.similar`) is one of its doors.

Every later step adds its doors to the harness's comparison and is checked by
the harness staying green. A headless console run opens no session
(`StateChangeDisclosureLawTests.cs:7-8`), so the session, peer and addon
principals are driven in-process. No GPU leg: the one door a headless run
cannot reach is the local HUD mirror, which is unfiltered until
[a local screen draws as its seats](#a-local-screen-draws-as-its-seats).
`worlds/debug/disclosure-probe.puck` becomes the harness's smallest fixture.

The oracle is the recipient's own stream: the transcript
(`WorldDisclosureTranscript`) and the comparison (`WorldDisclosureComparison`)
are described in [the CLI reference](../reference/cli.md#puck-disclosurethe-noninterference-harness).

Step 0 drives the seat console, presentation and replica sessions and a
session holding Edit over the rows under test. **Step 0b** adds the remaining
principals, each as another writer into the same transcript through
`RecordText` and `RecordBytes` under doors of its own, so existing fixtures and
the comparison stand unchanged. Each needs capture at its own boundary, because
its path is separate code the in-process session never runs:

- **A socket peer over QUIC**, recorded as the frames its connection writes:
  the peer wire's Completion lane (`WorldPeerWireFormat.EncodeResult`, already
  shared with the sessions' outcome door) and the projection stream
  (`WorldFederationProjectionSink`, `src/Puck.World.Server/WorldFederationProjectionSink.cs:65-108`),
  whose encoded projection deltas, definition leaves and named invalidation
  records (`ProjectionInvalidated` with its reason) are not the hydrated
  definitions a session sink is handed.
- **Observe revoked and regranted mid-run**, through the operator in both worlds
  at the same tick, recorded at the session sink's withheld span and resume.
  Step 1 routes `WorldSessionSink.Resume` through the cursor and tests both
  document tiers; an always-observing fixture does not exercise that path.
- **A federated traveller**, with transfer credentials and forwarding state:
  step 1's `WorldTravelerProjection` compares delivered projection identity,
  admission and route, with an authenticated-stream law for a hidden install.
  Step 0b still must drive those lifetimes in every paired game.
- **A mounted addon** (a WASM guest that records what it receives), at the ABI
  boundary: binds and writes use their own cached handles and verdicts
  (`src/Puck.World.Addons/WorldAddonRuntime.Cells.cs:76-128`).

The harness is not "green over the four games" until 0b has run; a step may
land before 0b, but its doors on those principals are unproved until then.

**No step opens a door before its protection lands.** The order puts the
delivery protections (the cursor, recipient-scoped versions, the delta over
images) first, since every later step changes what recipients are shown and
would otherwise show its own change through the old cache; the write door only
refuses more, never admits more, so it opens nothing; the layout lands with its
facet refusal in one step. Step 3 removes the duplicate write predicates; the remaining
read adapter and disclosure implementation stay until step 6 replaces their callers.

| Step | Lands | Check |
|---|---|---|
| 0b. Remaining harness ingresses | Socket peer, mounted addon, traveller and Observe revoke/resume feed the existing transcript | Paired wire/ABI events and session lifetimes compare equal; no claim of full ingress coverage before this row |
| D0a. Actual witnesses | Extend the existing typed payload/fuzzer vocabulary for W1–W8, H1–H3 and M5/M8; preserve positive controls | Record first difference or refutation for each. H1 varies only hidden `hand` membership while removing public `deck[x]`; include board/search conditional iteration. H2 interleaves an authority rule edit before an unrelated recipient edit. Vary private host/input/machine dependencies too. Reject unequal permitted images and all-refuse controls; retain RecipientOracleLawTests |
| D0b1. Declarations and acquisition wall | After D0a and D1, introduce the declarations-only carrier and restricted reader shared by existing kernels; remove full materialization from preparation. Move command and preparation consumers behind the same wall (former step 5), including operator-context minting | Build-negative fixtures reject raw definition/arena, seeds, lazy binders, IStateReader.Arena, constructor/callback/generic escapes and dropped faults. DISC001 and the public-surface law cover the moved consumers; touched projects build and existing doors retain conservative admission |
| D0b2. Static closure and validation units | After D0b1, declaration-derived security universes, transitive reverse closure, partitioned binding/relation/input validators; actual reads may add checks only | H1 empty/nonempty hidden member and branch variants have equal verdicts. A new unlisted read faults. Negative lookup, new declaration and enumeration invalidate correctly. Count sparse/HUD-bound writes, document edits and 1/400-row, 1/1000-recipient workloads, including retained edges; existing recipient admission is not relaxed |
| D0b3. Host preparation and reservations | After D0b2, envelope, face, population, solids, adjacency, spatial, machines and addons use declared reservations or transaction reads; no raw host store or late refusable install | Public placement edit succeeds in both restricted-deal variants at declared capacity. Private population, memory binding and input-selection pairs compare equal; prepared results install without revalidation. Count copies, scans and staged bytes |
| D0b4. Authority maintenance | After D0b3, rule, clock, draw, value and operator commit paths settle dirty units under authority access and atomically commit index and state; validation fault rolls back | Interleave rule firings and recipient document edits; no pending authority work reaches the recipient. Full authority validator agrees after every accepted commit, failed firings rewind host and arena state, reproduce affected authored scenarios; count rule work and retained edges |
| D2. One refusal and addon verdicts | After D1, neutral text/code at existing doors, operator-only detail, bind-by-name and per-cell verdicts; delete NotDisclosed | SessionWriteDoorLawTests and RecipientOracleLawTests; mixed absent/present addon bind succeeds, the present write lands and absent/withheld writes both answer NoSuchSubject; lint identifies authored typos. No added write capability |
| D3. Guard read universe | After D0b4 and D2, all user and engine-built guards use entitled images, including reflow ExpectedInputs; remove empty-selection and policy-tier shortcuts | Replica fresh/stale guards, hidden-only Omit changes, all lower-tier selections, mixed cell/input/spatial guards and permitted Placeholder count changes; engine-created batches obey the same rule |
| D0d. Adjacent read handlers | After D0b1, parked-body query and HUD template reads consume caller-stamped restricted operations; same acquisition wall | W8 paired handler transcripts include counts, deadlines and lifetime, with observed-body and readable-template controls |
| D4. Authored writable scopes, closed to recipients | After D0b4 and D2, writeScopes schema/DSL and structural membership, policy templates, durable contributor stamps, static closure and total exports; row/key/byte reservations and runtime outside-growth caps | Import/qualification/serialization round trip; refuse forged stamps, cross-partition domains, strict outside bindings and rules, unsupported fields and overcommit. A collector sees total absence without vetoing writes; private rows differ only for their authorized readers; schema and registry checks |
| D5. Proportional scope installation | After D4, operator-only scoped append/reshape/remove in reserved ordinal regions; generation-safe handles, tombstones and deterministic partition-local key compaction | Churn through more lifetime names than quota with bounded retained storage; stale addon handles fail, existing compiled rules and replica deltas retain identities. Zero outside rows validated/rules compiled/full arena copies with 1/400 outside rows; focused declare/write/remove scenario reproduces |
| D7. Every rebuild and policy transition | After D5, restart/reload/reset/load/source replacement re-offer scope rows through the same typed check; widening publishes existing data, narrowing reseeds | Restart with changed source, reload from source lacking guest rows, reset and load preserve eligible declarations; shrunken quotas and removed scopes drop deterministically with operator-only detail. Count/Placeholder changes are allowed observations; widening delivers old cells to newly entitled readers |
| D6. Open scoped input and migrate consumers | After D7 and D3, scope grants and partition read/write doors open with every protection installed; migrate default-tier auction bids, granaries feed and public-scoreboard addon bindings in this change | At Presentation/Frames, compare hidden flat-name row and absent/withheld second-scope variants; at Replica keep declarations fixed and vary hidden members only (L2). Hidden outside key-minting rule and declare/remove churn cannot change the admitted partition's quotas or key cost. Two bidders cannot read or overwrite each other's rows; verified reconnect recovers only its own partition. Declaring, reshaping, removing and reading own rows succeeds. Harness across actual addon/peer/local ingresses and authored input scenarios reproduces |
| D0c. Switch general writes | After D3 and D6, route Replica general writes, console raw edits, typed addon writes, detached composition, transforms and batches through the prepared-result door; refuse low-tier general forms after D6 has supplied their scoped replacements | W1–W7 and H1/H2 transcripts equal with successful controls; revocation, policy changes and final-member failure leave no partial effect. No raw recipient prepare/install caller or authority rerun remains. RecipientOracleLawTests stays; a new model field requires no hand-maintained security list |
| 6. Nothing else decides | `WorldStateDisclosure` the class and `WorldStateReadView` deleted; `view.Withheld` where `ReadsWhole` serves and the timeline's lambda gone; the documents updated: [the authority contracts](../../.claude/skills/puck-world/references/authority.md#disclosure-and-retention), [traits](../reference/state/traits.md#control-what-observers-learn), the Schema and Server READMEs, [worlds](../reference/state/worlds.md) | `puck references WorldStateDisclosure` answers nothing, and the harness is green over the five fixtures and the fuzzer |
| 7. Red team | The extension that seats AI agents as players over the harness (an `IPuckExtension`, [extensions](../reference/extensions.md)), each agent driving one principal in both worlds of a pair with inputs it invents, `world.state.similar` among its doors; a difference it finds becomes an authored script in the fixture | A red-team run over the five fixtures adds no new script, or every script it adds is green after its fix |

Steps 0 to 4 and D1 are in the code (the harness `WorldDisclosureFixture`,
`WorldRecipientView`, `WorldDeliveryCursor`, `WorldDisclosureImages`, the
derived write footprint `WorldMutationNames`, `WorldRecipientMutations` and
`WorldRowDeclarationNames`, `WorldServer.ValidateStateTransaction`,
and `WorldDefinitionValidator.TryValidateBoundUnits` and `Partitions`), and
their design is recorded in [the disclosure decisions](../decisions/state-and-language.md#disclosure);
the table lists only the open rows. The rows declare their dependencies
in the table. [A local screen drawing as its seats](#a-local-screen-draws-as-its-seats)
is its own step, outside the table: it uses the placement projection that
exists today. Step 6 follows D0c, D0d and D6; it removes remaining duplicate
read adapters only after their callers move. Step 7 follows step 6. There is
no D0c/D2/D3/D6 integration unit: D2 narrows output, D3 narrows guards,
D4–D5 keep scopes operator-only, D7 makes them durable, and D6 alone opens
recipient access and migrates low-tier consumers. D0c then switches general
preparation and retires the former low-tier routes. The old conservative
admission remains until a
route's replacement is complete; no intermediate row widens it. D1 is atomic
with its escalation closures, so it needs no later protection step. The
acquisition wall has one owner, D0b1, extended by D0b2–D0b3 for their consumers.
Where records and pools ([state and language](state-and-language.md#s7--records-and-pools)) meet this work, future policy
enters through the one disclosure predicate; scopes do not admit pools yet.

A fixture's contract is [the CLI reference's](../reference/cli.md#the-disclosure-fixture).

### D0b1 implementation checkpoint

D0b1 remains open. The sec1 change introduces a sealed `StateRowDeclaration`
beside the seeded `StateRow`; both use `StateRowShape` for domain and value
rules. A declaration carries neither cells nor storage cursors, a phase
sequence, a draw secret, an arena or a live value binder. `StateReadAccess`
checks whole-row admission before each operation, gives restricted callers
access-bound row handles and local key identities, copies vector payloads, and retains an unavailable
fault for its lifetime. Missing and withheld acquisitions of the **named row** throw the same
failure. This does not close the dependent-row existence channel R5: the
[structural write footprint](#the-structural-write-footprint) still owns that closure.
`StateReadRow` binds a row to the access that acquired it, with no public ordinal;
authority catalog ordinals enter the shared kernels through explicit overloads.
`StateReader.ReduceRaw` and `DomainOrdinals` use these operations for
authority and restricted access alike.
Vector detachment uses `CellValue.DetachedCopy`, shared with pool seed records
and disclosure images.

Private draw sites install their keys at authority load and whole-row
composition through `WorldPrivateDrawKeys.InstallRow`. An operator editing
a row reads its replica declaration. Submitting that declaration preserves
the installed key, and the source contract refuses a submitted secret.
The [generator reference](../reference/state/generators.md#keep-draws-private)
describes authority recovery and what a published world carries.

`world.state.cell.set` now acquires only the addressed submission link. It
sends the raw operand for every row kind, and compose interprets it after
admission against the candidate produced by earlier writes. A console handler
cannot branch on a private row's kind through this command. This also removes
the declaration preflight for rows whose kind changes during the same drain.
Restricted declaration acquisition admits its row bindings and omits a draw's
source and program. Bindings into other sections still require wider entitlement.

`CommandDefinition.OperatorWithWireArgs` receives a registry-minted
`OperatorContext`. `WorldServer.AcquireOperatorAuthority` and the resulting
`WorldOperatorAuthority` check the addressed world's live Operate grant.
That live grant, not the registry's mint alone, is the authorization boundary.
The capability exposes only hash operations, checked under `AuthorityGate`;
it exposes no retained arena or definition.
`world.state.hash` now uses this route, including its component digests. An
ordinary command context cannot acquire that capability. Other operator
commands and composition roots have not yet migrated.

Replica observation rows never carry `Draw.Secret`, including unrestricted
operator replicas. `WorldStateDisclosure.DiscloseRow` removes it for initial
documents and refreshed image skeletons; authority persistence keeps it.
`DisclosureReviewLawTests.ReplicaDrawsNeverCarryTheAuthoritySecret` failed for
both public and restricted rows before this correction and covers both plus
operator observations and the authority control.

`WorldDocument.TryPrepareMutation` now admits before choosing the state or
document route. Successful transaction completion is the sole constructor of
`WorldPreparedMutation`. It checks the transaction's sticky read fault before
transferring ownership of the journal mark or staged document resources. A
refusal rewinds the mark or disposes the plans. Exact-change guards take both
samples through the transaction's read access.

Rule row lookup returns sealed declarations for authored and generated rows.
Transform prices read the declared sampling algorithm and bound cell metadata
without examining stored cells. A private stream keeps the same price when
its observation omits the key. Execution requires a matching provisioned key.

A mixed rule firing submits its ordered document edits once. Settlement reads clocks
for newly introduced rows and materializes a row only when inverse board settlement
needs its cells. Filtered and ranged rule reductions share the admitted reducer.
A filter row must be admitted even when the primary row is empty.

The whole-preparation invariant remains open. General document staging and
detached decision prognosis still export the live arena. Candidate validation
takes the current and proposed seeded definitions. For example, compiling a
literal key can inspect the current keys of its domain row, and journal admission
builds a layout from the seeded section. Removing those seeds today changes the
answer. These consumers need admitted membership and layout operations.
Classification, validators and transform kernels still have raw access.
The world-wide declarations carrier, compiler and evaluator migration
(including `IStateReader.Arena` and the seeded rows in `RuleCompileContext`),
removal of lazy authority binders, raw server surface closure, DISC001 and the
remaining negative fixtures are D0b1 work. D0b2–D0b4 depend on that wall.

`DisclosureSurfaceLawTests` compiles an external consumer against the production
assemblies. Its positive control uses the admitted row and operator APIs. Eight
negative cases cover seeded cells, a draw key, a seeded-row cast, arena access
through a callback, a handle ordinal, clearing a fault, constructing an operator
context and naming the prepared result. Raw compiler and evaluation contexts,
full-world preparation and command-module constructors and generic constraints
still need their own closure and checks.

`StateReadAccessLawTests` covers access-bound handles, sticky failure, detached
vectors and declaration acquisition. The console acquisition laws observe
settled compose results and denied echoes, including numeric, add and multiword
text writes to a row declared earlier in the same drain. Operator acquisition
laws cover revocation of retained hash capabilities. These checks cover the
checkpoint's stated invariants; the complete D0a witness packet and D0b1's
build-negative/public-surface fixtures remain open.

### Write-door footprint checkpoint

The derived write footprint is built and recorded in
[its decision](../decisions/state-and-language.md#the-write-doors-footprint-is-derived).
At the declared level it closes W1, W2's named indirections, W3, W4's declared
reverse relations, W5 and W6's row-verb pre-read.

Where it stops: the footprint is the declared relation. A check that reads past
it stays a review obligation until the restricted transaction (D0b1 to D0c)
makes every read go through admission: the `document` validation partition's
reads of units a document write does not name (the
[validation partition checkpoint](#validation-partition-checkpoint)), shared
ceilings and the key table, and input selection. A state write's binding validation is scoped already (the next
checkpoint). Below `Replica`, the footprint still refuses by declarations the
writer is not delivered, so a `Frames` or `Presentation` session holding Edit
learns a withheld declaration sits in a write's footprint;
[the structural write footprint](#the-structural-write-footprint) chooses
declaration entitlement for general writes and closed scopes below, and nothing
enforces it yet. The coupling also costs a capability: a
recipient's write into a row that a withheld declaration names (a live
audience row, a knowledge source) is refused, where the token-domain relation
alone admitted it. That writer's route back is below.

### Bound-write validation checkpoint

Bound-write validation is built and recorded in
[its decision](../decisions/state-and-language.md#a-recipients-state-write-is-validated-only-as-far-as-its-rows-reach).
It closes H2 for state writes, and D0a's H1 witness at the door; the board and
search forms of H1 remain for D0a.

Where it stops: a write into a row a creation's id or a look's name is bound to
(`WorldStateDocumentValues.BindsIdentity`, which reads exactly those two
positions; a reference to an entity, such as a look's creation or an
assignment's rows, is not an identity) renames an entity every unit naming it
refers to, so it is still validated whole for every writer, and H2 stays open
there until references get a unit of their own. A recipient's write into a
row bound outside the registered units (a spawn point, a kit assignment, the
exposure, a view program, a binding overlay) still reaches whole-document
validation and can carry H2; giving those sections units of their own closes
it. A document write is judged by the units it reaches (the next
checkpoint). Input selection (`Input.TryPrepareAll`, `TryPrepareBodies`) still
reads every owner's selection inside the same validation (D0b3). A placement
unit's checks between placements (solids, the envelope, one board per
topology) see only the unit; they are D0b3's reservations.

### Validation partition checkpoint

D0b2's first cut, document validation partitioned by the unit each check
reads, is built and recorded in
[its decision](../decisions/state-and-language.md#document-validation-is-partitioned-by-the-unit-each-check-reads).

Where it stops:

- **The `document` partition still reads across sections.** Placement moves
  run the reached placement rows alongside the shared checks, including the
  placement reservations, and a creation shape change still reaches those
  checks. State declarations remain in the document partition. Narrow them
  next, starting with the declaration map other validators resolve against.
- **State values** stay with the touched-row walk
  (`TryValidateTouchedStateRows`, which counts its rows as units) and the
  bound-write walk above; the runner does not yet derive a value change's rows
  from the two documents, so a value mutation is still classified by kind
  (`IsValueMutation`).
- **The recording sees reads through the document's properties.** A derived
  table cached per definition (`WorldFaceCatalog.For`, `WorldInputCatalog.For`,
  `WorldStateDocumentValues`' referenced-row sets) notes its reads only when it
  is built, so a partition reading one on a cache hit records nothing; no
  partition outside `document` reads one today. The shading-alone privacy of a
  creation row is a declared facet, not a recorded one.
- **A full reload** (`WorldRebuildPreparation`'s full install) and a load still
  admit the whole document, as a load must.

### Routes back for the writers the derived footprint refuses

- **A write into a row a withheld declaration names** (a live audience, a
  knowledge source, a witness). The lawful route is an inbox the writer reads
  whole and nothing else declares over, collected by the authority's own rule
  into the row the withheld declaration names: the standard package's
  `sealedInbox` and `collectSealed` (`worlds/standard/sealed.puck`), which the
  auction, deduction and skirmish games and the standard's Hearts and Crazy Eights use. A rule is a program, not
  a declaration, so the inbox's footprint is the inbox alone. D4's writable
  scope makes that closure structural (the validator refuses an outside
  declaration over a scope row), and D6 migrates these inboxes to scopes.
- **A guard below `Replica` over state values** (named inputs or an expected
  definition used to protect a read-modify-write). The lawful guard is
  `ExpectedCells`, a cell expectation over a row the writer reads whole, which
  the door answers by the writer's policy at every tier.
- **A spatial read or named placement inputs below `Replica`**, which is what
  `WorldServer.Reflow` builds for its requester. There is no route yet: the
  census reads placement geometry, and the guard is fingerprinted over the
  authority's document, not over what a `Presentation` session was delivered.
  D3 answers an engine-built guard over the requester's delivered image (a
  presentation projection carries placements); until then a reflow below
  `Replica` is refused by its guard's shape, and a `Frames` session, delivered
  no placements, has no route by design.

D6 itself is not built: by this table it follows D7 and D3, and its writable
scopes are D4's schema, closure and reservations, D5's proportional install
and D7's rebuild preservation, none of which exists yet.

## Presentation and derived-product disclosure

1. **Withdrawal chokepoint.** Authority-decided revocation cuts, in-order stream delivery, the withdrawal reset with generation-owned state (`ShaderPipelineRenderNode.WithdrawIfRetainedEnded`, `ResetIfCheckpointStale`, `RenderGraphSlotResults`), the presenter's owed replacement and sharing by proof (`WorldScreenBinder.DescribeFrameDoor`) are in the code. Open, in [the memo's build order](disclosure/withdrawal-chokepoint.md#the-build-order): the offscreen and windowed checks of steps 3, 5 and 6; step 4, the mirror per access span and the holder per route, so rate-held, paused or standing views (`SdfWorldPasses.Refresh`) drop withdrawn pixels at once without evicting other entitled viewers; step 7, the mesh fence; and step 8, the picture checks on a held-refresh frame with an in-flight GPU job.
2. **Shared derived-product fetches.** Admit cross-process/shared-store mesh fetches only for publications whose analytic source program the viewer may observe; verify against tampered products (removed part, swapped material id, flipped normals) alongside [iteration](iteration.md#3-cold-bake-checks--candidates).
3. **Light across portal openings.** Gate destination-published pre-exposure portal light (both directional samples and averages — coarse averages still leak private deals) per viewer on the destination authority; fall back to local light on revocation. Verify by extending `WorldDisclosureRun` on `worlds/debug/crazy-eights-disclosure.puck`.

## Open items

- **A reveal may order the presentation stream by a hidden change:** the retired shedding fixture's `late-swap` pair
  (a key renamed in a hidden hand and the deck) failed when a seat showed a card (a held card turned public):
  `session:presentation` received a body `deliver.snapshot` before its `deliver.state` in one world and after it in
  the other. The Crazy Eights fixture (`worlds/debug/crazy-eights-disclosure.puck`, passing) reaches no reveal yet:
  extend it through a hand's end, where every hand is shown, trace which hidden change orders the presentation
  stream's doors, and fix the stream so its order is a function of the recipient's view alone.
- **A rule deciding for an audience reads as that audience reads:** the arena serves an audience binding only rows
  its readers may read by declaration (`ArenaFence`), which leaves three things. A row or containing zone whose cells
  may carry their own visibility is withheld whole, so a computer at a hand kept in one row of per-cell policies cannot
  decide as its seat would: that needs the binding evaluated over its audience's view, withheld cells absent as their
  hidden policy shows them. World facts beyond rows (bodies, fields, placements, hosted screens) are not judged, and
  need a fact answered only where that view holds its reach. And a fact is handed the whole arena
  (`IStateReader.Arena`), so the members that name no row (the journal's entries, the key table, the layout, the move
  and revision counters) are withheld from facts by convention: hand a fact a reader that carries only the row
  members. A transform's and a search's firing refusal (`ArenaTransforms.TryEncloseAudience`, `ArenaSearch`) tell a
  destination's readers that a withheld cell exists; settle whether they owe a declaration-only judgement too.
- [high] **A nested row's chain is not read by every consumer (lane `disclosure-chain`, a Codex Sol lane, running at
  hand-off).** `StateCatalog.AdvanceChain` and `WorldStateDisclosure.Observer` answer whether a recipient reads a row
  nested on others, but a review by another family, argued from source, finds four consumers judging a row by its own
  policy and zones alone: P1 (high) `WorldPlacementAudiences` tags a responding placement that reads a public row
  nested on a restricted parent as neutral, so a shared residency draws it to excluded viewers; P2
  `WorldProjection.PresentedRows` adds chain parents for every recipient rather than per recipient; P3
  `WorldDocument.TryComposeBatch` seeds `ReadersFrom` audience rows without the chain and refuses authorized writers;
  P4 `WorldRecipientView.Includes` at the presentation tier disagrees with what the projection reads. The brief: one
  door answers what governs whether a recipient may read a row (its policy, containing zones, chain and readers-from
  rows), shared with `ArenaFence.Judge` if they ask the same question, and every consumer reads it; a law per real
  finding; then resolve `RefuseHiddenClocks` and `RefuseHiddenBindings` through the catalog, and move the projection
  laws to a view and cursor so the cursor-less feed overloads can go.
- [high] **The audience fence's first review (another family, argued from source, unverified).** Its stated invariant
  (while a fence is installed no `StateArena` member serves a withheld row, and nothing a fenced firing decides depends
  on a withheld row) fails in eleven places. Verify each against the code before fixing; F1, F2, F3 and F11 sit in the
  scheduling code the due list's redesign reworks, so take them after it lands.
  - High, leaks or divergence: F1 `RuleEvaluator.SweepFamily` lifts the fence around `FamilySnapshot.Stands`, so a
    fenced family sweep reuses another rule's snapshot of withheld members (judge each member's structure version under
    that member's fence instead); F2 `WorldRuleHost.TryFactVersion` runs `DeriveFacts` (every rule's facts) inside the
    fence (run the host's bookkeeping unfenced: it decides only versions); F3 `RuleEvaluator.ClockWake` asks
    `NextLiveChange` of every clock row under one member's fence (project clock rows by member as `RowsFor` does);
    F4 rewinding an undo group whose members wrote a withheld row outside the group's rows (judge the group's audience
    over every member's decisions, and carry that closure on the undo plan); F7 `ArenaFence.Judge` unwraps a paced walk
    row after the zone and token-domain checks and follows zones, token domains and chains one hop only (unwrap first,
    judge transitively with a cycle guard, as `WorldStateDisclosure.Observer.ReadsWhole` does).
  - High, false refusals or state left behind: F5 `PrepareTransactional` and `ProposedPairLive` materialize the whole
    arena under the fence, so every audience rule that queues a document effect faults (stage a document-only effect
    without materializing); F6 a decision binding's state (`DecisionBinding`) changes outside any journal scope before a
    fence fault unwinds (restore it on the fault).
  - Medium: F8 `StateArena.TryWriteLive` settles nested clocks through the fenced arena, faulting a legal write to a
    public clock that a private nested chain hangs off (settle through an unfenced adapter, as `Commit` does); F9 the
    `key.IsValid` pre-checks before arena calls (`RuleReads`, `Operands`, `RuleEvaluation`, `RuleEvaluator.Effects`)
    make the unfenced key table decide whether addressing a withheld row faults or reads absent (let the arena admit
    first); F10 `ArenaFenceLawTests` skips every property (`Rows`, `Layout`, `Journal`, `Keys`, `MoveSequence` and the
    revision counters), classes `WatchLaneTouches` as naming no row, and `FlagOpenRows` does not filter the lane
    roster's rows.
  - Low: F11 `RuleEvaluator.GuardCloses` lets a fence fault escape where `ClosesRun` catches it, so binding order and
    scheduling decide which conjunct faults.
- [high] **A remote seat gets the neutral theme and interface.** `WorldProjectionDocument` carries neither the
  `theme` nor the `interface` section, so `WorldProjection.TryToDefinition` rebuilds a definition without them and a
  remote seat draws the engine's defaults (`WorldThemeResolve` reads `WorldDefinition.Theme`) where a local seat draws
  the authored ones, against the bar that a seat on another machine plays exactly as a local one. Carry both sections,
  and observe, anchor and refuse their state reads as an overlay layer (`WorldPresentationLayer.Overlay`) as the HUD's
  are, rather than leaving them unobserved as now.
- **Seat-reachable control verbs:** audit `player.confirm` (`PlayerCommandModule.Admission.cs`), `player.assign` (`PlayerAssignmentCommand.cs`) and `pipeline.commit` (`CommandAudience.Anyone`) and restrict them like `player.claim`/`pipeline.load`.
- **Growth reservation leak:** a growth's price (`ArenaReservation.Price`) is proportional to the growing row, but `WorldRuleHost.Growth` still admits it against the arena byte and retained-journal ceilings, which every row's reserved room fills, hidden rows included; admit memory against declared ceilings once at load.
- **Search plan validation:** `WorldSearchCompilation` currently inspects live token counts/positions on every install; replace with declared relations (codes keyed over tokens, companion named by key).
- **World seed split:** separate disclosed layout seed (for noise/scatter placements/deals) from authority-only draw seed (`GeneratorEngine.ComputeSeedState`); check first whether a replica can predict hidden draws today.
- **Deferred keyframe ticks:** keep planned keyframe slot indices in `WorldPersistence.TryCaptureCheckpointCore` when an operator edit defers capture so keyframe timing cannot leak pending edits.
- **Body interest I1 & `world.identify`:** finish authority-granted camera/window anchor, hysteresis and priority accumulator under [replication](replication.md); confirm whether `world.identify` stays view-scoped or becomes operator-only.

---

[Plans](README.md) · [State and language](state-and-language.md) · [Open items](open-items.md#security-review)
