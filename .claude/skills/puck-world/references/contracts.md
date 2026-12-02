# Contracts that bite

The World's cross-cutting contracts: the ones a change to the engine, a world
document or a console verb breaks without any one subsystem's reference naming
them. [The skill](../SKILL.md) routes here.

**Native capture stays.** Gameplay clips and microphone input are product
capabilities even with no current world caller; the `media` skill lists what
stays ([capture](../../media/SKILL.md#contracts-that-bite)).

**Determinism** is AGENTS.md rule 4. Here the simulation rate is a document field
(`WorldDefinition.Simulation.RateHz`, dividing 50400 exactly). Every
entity advances on the server from a `PlayerIntent`; poses never come from
outside. Client code is presentation: floats are fine there and nothing feeds back.
A `probes` row plays on the wall clock, so an `axis` binding (a probe channel
into the input router) makes every test world that imports it refuse
`puck test --reproduce`; the debug world's `beacon` probe (`probe-beacon.puck`)
uses `parameter` bindings, which write presentation only.

**The acting principal.** Every mutating ingress consults the acting principal
before any mutation. The ingress stamps identity (`SubmissionEnvelope.Principal`
on the wire, `CommandContext.Principal` for console text); handlers read
`context.Principal` and never construct a principal, which would launder an
identity. A refusal distinguishes what a grant composes from whether the subject
is legitimate for the actor. Client code never mutates local state before the
server's verdict. Trace the acting principal stamped at ingress when debugging
a refusal; constructing a `Principal` in a test bypasses the path under investigation.
[authority.md](authority.md)

**A toast narrates a player's own act.** `WorldToastPolicy` decides from the
echo's acting principal: a `Console`-stamped write or grant (stdin, an MCP or
control attachment, a sweep or schedule prelude, a session screen's admission
grants) reports through the console row, stderr and `host.log`, never the
toast. `world.hud toast` reads the toast store in any shape
([HUD](hud.md#verbs)).

**Read through the caller's disclosure.** A console read-back reads the
`WorldStateReadView` its acting principal is minted
(`IWorldConsoleAuthority.ReadView`), never `WorldServer.Definition` directly.

**One pipeline for change.** A `WorldMutation` buffers through the ordered
domain, drains FIFO at the tick boundary, composes a candidate, revalidates the
whole document, capacity-checks, swaps atomically, journals and delivers. The
install rebuilds only what the candidate changed: `WorldDocument.InstallKindOf`
answers value, presentation (a creation edit that changes shading alone keeps the
arena, the rules and the population) or full, once per prepared mutation
([what an install rebuilds](../../../../src/Puck.World.Server/README.md#what-an-install-rebuilds)).
Within a full install each compiled product (population, solid field, envelope
fit, addon and machine hosts) rebuilds only when a part of the document its build
read changed (`WorldDocument.PlanProducts` over the reads `WorldDocumentReads`
records); no list of mutation kinds decides it, and a new document member needs
a property that notes its part (`WorldDocumentInputs.cs`). A value memoized per
definition (an input catalog, a register plan, navigation domains) is held in a
`WorldDocumentDerivedTable`, which notes its derivation's parts on every lookup:
a raw `CodeDerivedTable` keyed by a definition fails the build (CACHE002) unless
it carries `[SideTable(reason)]`, since it hides them from a build that finds
the value held, so what a product read, and the rebuilds an install plans, would
depend on which caller derived first, and a replay whose restore built from a
fresh document plans different rebuilds than the live run.
Document values never change once built; binding, resolving and flattening copy
only the paths to the references they replace (`WorldStateDocumentValues`). Rule
effects write the tick's `StateArena` and publish once at the end of the tick.
Rendering derives from the delivered definition. The step order and the
add-a-kind procedure: [mutations.md](mutations.md).

**Paths resolve beside the document** that names them (`WorldDocumentPaths`);
shipped engine content resolves through `PuckPaths.Shipped`.

**A reload is a keyed delta between two source revisions.** The authority keeps the
revision of the source it last took (`WorldServer.SourceRevision`: the document the
source composed, drew and settled to, and its content pin), set at boot, load and
reload and retained in checkpoints. A reload runs through one door, `WorldReloadDoor`,
with a reader per source: `world.reload` (`WorldReload`) reads a file, and a silo row
reads its published definition (`WorldHostedOrigin.ReadPublishedAsync`). The pin is the
hash of the composition read, before any draw, whichever reader read it. The door
captures that revision on the pump and reads the source on the thread pool as an edit
(`WorldDefinitionLoader.TryLoadFileForEdit`: composed, drawn and settled, never
admitted, so only the authority validates). A source that still composes to the
revision's pin is not parsed or sent: the verb answers that it is unchanged. Otherwise
it cuts the delta from member bytes (`WorldReloadDelta.Between` over
`WorldDefinitionMembers`, which slices a definition's compact canonical bytes per root
member with a digest each): only members whose digests moved are diffed, each proved to
merge and carried whole when its delta cannot be. The wire carries the patch, both
revision pins (digests over member digests), the directory and the source pin. A door
runs one reload at a time: one begun while another is reading or awaiting its verdict
waits, then captures the revision, so the last save applies cut from the last accepted
revision; never capture a revision outside `Begin`'s queue. A refused reload asks its
host's explanation off the pump (`explain`); the desktop's names a restart owed when an
engine source in the checkout is newer than the running build (`WorldBuildCurrency`).
What the operator holds for the session (the window's size and place, levers,
`view.override`, the state rows and document row lines `WorldPinLedger` records (a state row an
operator line wrote is saved whole as it stands, its value with its `advance`, so a held clock
comes back held at its time), seat registers
that differ from their initial values or that an operator wrote, seat poses) survives
a reload by living outside the source revision; `world.pins save` and `world.pins
restore` carry it across a restart, and `pins: true` on `puck_world_stop` and
`puck_world_start` runs them. A register line is `body.register <name> <value>
[body]`, the operator's write of any declared register, ephemeral ones a rule keeps
included (noclip): it enters the tick as the tape-recorded `WorldCommand.StageRegisters`
that `body.state-load` also stages, and the authority refuses it from a non-operator.

**The authority merges the delta over the live document.** Its preparation
(`WorldRebuildPreparation`, on the thread pool when `WorldServer.PreparesRebuildsOffTick`, which the desktop's job pool and a silo row set) reconstructs the next
revision (`WorldReloadDelta.TryReconstruct`; a sender in the same process hands over
the revision it built, sharing every unchanged row with the last), then merges it over
the live document (`TryMergeOver`): a member the live document still holds as the
revision's own instance takes the next revision's, and any other member merges three
ways (`WorldDocumentBasis.MergeThree`). The source wins every row both changed, and the
verdict names each such row (`the source won over the session's edits at …`); every
other live edit stands. It classifies the candidate by which root members are other
instances (`WorldDocument.ReloadInstallKindOf`) and validates once, as the kind needs:
nothing installs when nothing changed; state values alone take a value install;
creations changed only in shading, and shade programs, take a presentation install;
anything else is admitted whole and takes the full install, which seeds again only the
rows the source changed (`WorldDocument.NameReloadEdit`) and keeps every other row's
live value, the rule latches and the lattices' cells. No reload deals placements again.
`ApplyRebuild` takes the preparation while the revision and the live document it was
merged against still stand, and merges again on the tick otherwise; a replay drive
re-reads the file and runs the same cut and merge. The verdict names the members it
changed. `world.reload.stale-base` names a delta cut from another revision,
`world.reload.target-mismatch` one that does not reproduce its pin. A file reload
adds the accepted edit to the journal. `world.undo` restores the prior live
value and leaves the source file as saved
([the live edit path](../../../../docs/plans/iteration.md#the-live-edit-path-step-3)).

**A saved file reaches the World as a reload, in whichever world it belongs to.**
`world.reload` reloads every world running in the process, the boot world and each
instance a portal, painting or console started beside it, each from its own source
through its own `WorldReloadDoor` and console link (`WorldReload`); `world.reload
instance:<name>` reloads one. A world still at the revision its authority holds
answers unchanged. A local operator's `.puck` source boot enables `world.watch`
from the loader's file facts; the watch follows the compiler inputs of every running
world's source (`WorldInstanceHost.SourcePaths`) and queues an ordinary
`world.reload` after a quiet moment (`CompileInputWatch.DebounceMilliseconds`). A save while its reload is in
flight is held and folds, with every later save of the burst, into one reload of the latest text queued after the
verdict and a fresh quiet moment. A source that does not compile, or that still composes to the running revision (a
comment or formatting edit), applies nothing. The watch writes one `[world.watch]` stderr line per decision (`reload
held`, `coalesced N saves`, `refused … kept the last good document` with its diagnostics once, `unchanged`). `world.shaders.reload` reaches every residency
the binder renders through (the world's own, each view's, each routed and infinity
scene's), and a scene shown later starts from the reloaded kernels. `world.counters world.boot`
reports watch pump calls, stamp queries, content reads, and presentation
deliveries (one per recipient) with the rows they carried and the bytes a wire encoded them in. A value you only want to
try goes through `world.row.set`, which installs by kind (`WorldDocument.InstallKindOf`)
and survives a later reload that does not change the same row.
[The authoring loop](../../../../docs/plans/iteration/authoring-loop.md) holds the
measurements and the design that joins the two doors.

**An import names; the named file decides what it brings** (a library hands
over its `let`s and templates, a document composes into the importer at load;
[puck-dsl](../../puck-dsl/SKILL.md#grammar-that-bites),
[composition](documents-composition.md#document-composition-basis-and-imports)).

**A composed console operation is a `commands` row, not a C# verb.** The
owner's ruling: console commands are easy to author and compose for safe
operations, without C# work for each. A document's `commands` section names a
command (`debug.go`), its typed parameters and the console lines it runs; the
registry answers it beside the engine's verbs (`help`, bindings, wheel
sectors, `run <name>`) and `world.reload` swaps the set. It runs each line
under the caller's own principal and session policy, calls only what a binding
may name, and never takes an engine verb's name
([reference](../../../../docs/reference/commands.md#document-authored-commands);
code: `Puck.Commands/AuthoredCommand.cs`, `CommandRegistry.Authored.cs`,
`Puck.World.Schema/WorldConsoleCommand.cs`). Write a C# verb only for what no
composition of existing verbs expresses. The debug world's `places.puck`
(`debug.go <place>`) is the live example. Adding, renaming or changing the
bindability or audience of a C# verb owes `puck verbs` (regenerates the
catalog `puck compile --validate` checks authored commands against). The verb
boots `worlds/debug/gallery-root.puck` headless and windowed and takes no
`--world`; it is a GPU leg, so a lane (which boots no World) names the owed
regeneration in its hand-back and the lead runs it.

**Rule faults and firings belong to the `state` skill.** An `Outcome` carries a fault to the deciding
place, an operand never evaluates an expression, a firing is one journal scope closed through
`RuleEvaluator.Commit`, and `OutcomeAnalyzer` holds the rest at build time; the
[state skill](../../state/SKILL.md#faults-firings-and-the-one-door) owns the full contract.

**A body's producer stands down and resumes through one door.** One world, many
perspectives ([decision](../../../../docs/decisions/play.md#the-game)): a world's
people and vehicles are real bodies a seat can take over. Every producer kind
(curve, navigated, designated, steering, flock) stands down for a set of reasons,
`BodyProducerStandDown` (`Held`, `Possessed`), kept in the population entry's
producer state and changed only through `WorldPopulation.SetProducerStandDown`
and `SyncPossession`. While any reason holds, `WorldPopulation.StageProducer` runs
the body as one naming no producer: it stages the inert intent and clears the
route, curve station and flock seed. When none holds, the next producer step is
a producer selection, so the producer starts from where the body stands: a curve
follower at `CompiledCurvatureSpline.NearestStationRaw`, a navigated body routing
again to its register's goal. A rule holds a body with `holdProducer(key: …)` and
releases it with `releaseProducer(key: …)` (`WorldProducerHoldEffect`).
Possession is derived, never stored apart from the grant table:
`WorldEngagement.FoldTick` marks every body that a participant's control set names
while that participant holds Drive over it, once a tick after the rules, so a
`body.engage body:<n>` with `world.grant seatN drive body:<n>` stands the producer
down from the next tick and `body.disengage` resumes it. A possessed body moves at
the full rate (no autonomy batching). Rules read the reasons through
`producer(each, held|possessed|down)` (`$producer:`), so a schedule skips a
possessed citizen (`worlds/standard/citizen.puck`) and a crossing holds a vehicle
on any route (`vehicleCrossings` in `worlds/standard/vehicle.puck`).
`body.control <body>` with no mode echoes the reasons. The reasons ride the
producer continuation section, so checkpoints, replays and scoped replays carry
them; `worlds/debug/possession-tests.puck` holds the crossing and possession
scenarios. A craft a seat flies (a ship) is the same mechanism: a body with a
producer, possessed.

**A claimed avatar enters a world through one door.** A world exports avatars (`seatDefaults.avatars`, written by
the standard player module), `WorldAvatarModule.TryExport` gathers one into a module (a `WorldDefinition` fragment of
kits, looks, creations, motion programs, registers and selectors) named by its content key (a `ContentPin`), and an
identity claims a key (`WorldIdentity.Avatar`, carried in its projection). `WorldAvatarInstall.Install` is the only
way a module's rows enter a world: the authority-only `InstallAvatar` mutation composes through it under the world's
`seatDefaults.admit` (`Accept`, `Restyle`, `Substitute`, tried in order; the standard's is in `character.puck`),
naming every row under the module's hash and installing a marker selector, so a second install adds nothing. Two
doors submit it, both as the world's own program: `identity.avatar <avatar|none>` (the taped `ClaimAvatar` command,
which derives the install untaped and sets the claim) and a committed arrival (`WorldTransferEscrow` through
`WorldServer.InstallClaimedAvatars`, taped, since it resolves the module from the host's `WorldAvatarModuleTable`,
which holds every admitted world's exports and every claimed module). Installed selectors carry the module's key
(`WorldRowSelector.Avatar`) and select only bodies whose identity claims it; never author a selector or row by hand to
give a visitor a look. The avatar lab proves the crossing; what remains is
[H10](../../../../docs/plans/hub-and-saves.md#build-order).

**Narrate through the hub.** Server never writes to `System.Console`; every line
is a `WorldOutputHub.Narrate` call, bound to stderr (or stdout for answers) by
the composition root.

**A presentation field query keeps its answer on its owner.** An effector's
surface probe and the chase arm's clearance sweeps answer through
`WorldFieldAnswer<TQuery, TResult>.Ask`, held in the registration's
`EffectorProbe` array and in `WorldCameraClearance`'s one slot per question,
never in a shared or thread-static ring. The query states its reuse bound
(`IWorldFieldQuery.Covers`) and a reuse that cannot prove it marches. A surface
probe (`WorldSurfaceQuery`) is reused as held only for bit-identical inputs,
since a ray's hit is not continuous in its origin; another ray is carried
(`IWorldFieldQuery.TryProject`) onto the held hit's tangent plane while that
point stays within half the reach of the hit and two point reads prove
the surface there and a clear start, so a walking foot marches once per stretch
of ground. A clearance sweep of eye radius `r`
along a boom of length `L` is cast at `r + m` (`m` is `ReuseMargin` times the
body's scale) and reused while `|Δtarget| + L·|Δdirection|`, plus a few Q48.16
steps of rounding, stays within `m`; the reused room then lies between the
rooms the current question finds at `r` and at `r + 2m`, so the eye never comes
nearer geometry than `r`. A target inside geometry (the obstructed overlap
test) keeps exact inputs. `world.counters world.field-queries` reads requests,
skipped, reused, projected and marched per family; a headless World poses no creation and
places no camera, so it counts none. The field itself is a regional evaluator
(`SdfFieldEvaluator.IndexesRegions`): a march's samples walk the chains near
them, not the whole static world, to the same answers. `world.counters
sdf.point` reads instructions a sample and `sdf.regions` the regions recorded
([region tapes](../../../../docs/rendering/sdf/handbook/queries-and-determinism.md#region-tapes)).

**Mint generated names through `GeneratedName`** (`$` inside a document, `~` in
a path), never by concatenation.

**A compiled world's code identity is one closure walk.** `CompiledWorldChunks.Code`
roots every registered producer's contract methods and initialization in the shared
`Puck.Assets.CodeClosure` walker, whose `EngineBuild` keys compiled worlds (custom
chunks included) and filters hot-reload updates to the types the closure reads. The
mesh bake and generated machine images share the walker. Keep container and cache
transport outside the producer closure; a whole assembly MVID is not a derivation key.

**The screen binder's device work lives in `WorldScreenBinder.Device.*`**, the
prefix `build/CoverageHardwareOnly.txt` lists: what needs a GPU device or its shared
resources, the frame presenter, the render graph's running instances, or a
camera or capture handing over frames. `WorldScreenBinderLawTests` reaches every
line of the other binder files on the CPU, so a binder member that needs no
device lands there with a test.

**Adding an authorable feature owes, in one change:**

1. Search `src/Puck.World.Schema` for existing vocabulary first; the value
   often exists already. A camera tunable belongs to the seat camera path:
   framing and pitch limits in `views.seatControl` and the camera program's ops
   (`views.seatRig`), input feel in `seatDefaults.seatCameraFeel`
   (`WorldSeatCameraFeel`: pointer `yawSensitivity`/`pitchSensitivity` in
   radians per pixel, `stickLookRate`, inversion, gyro; absent means zero
   response). A seat reads the feel of the document that owns it: the world's
   for an unclaimed seat, the claiming identity document's own
   `seatDefaults.seatCameraFeel` for a claimed one. So a value for one seat (one
   player's preference, which travels with them) belongs in that identity
   document, and a value in a world's basis changes every world built on it.
   Its console row path is `playerDefaults.seatLook` and its read-back is
   `world.view.camera`.
2. Author the value as a document record with a default that preserves today's
   behavior. Behaviour is an operation, or an operation's parameter, in the
   program vocabularies (the owner's ruling): body movement in
   `bodyMotionPrograms` (the program carries its ops' parameters, as `target`
   and `planarTarget` do), camera framing and smoothing in the camera program's
   ops. Never add a knob to a kit or tuning record beside them; where a
   hard-coded behaviour blocks a program from expressing something, move it
   into an op the program authors.
3. Validate it in `WorldDefinitionValidator`, refusing by name, inside the
   validation partition that owns its part (`WorldDefinitionValidator.Partitions`,
   in `WorldDefinitionValidator.Partitions.cs`). A partition declares every part
   it reads, and a run that reads past them refuses the document by the
   partition's name: add a part the check reads to its `reads`, never move the
   check into a partition only to escape its declaration. A self-contained
   section gets a partition of its own, so an edit to it validates it alone.
4. Sweep the shipped worlds; parsing is strict and refuses unmapped members.
5. Add a read-back verb that echoes the decision (`world.why`, `world.grants`,
   `world.status`, `world.hud` are the pattern).
6. Fold any derived cost into `world.budget`.

Then regenerate with `puck schema --bootstrap` (JSON Schemas, the dashboard types,
`WorldModelShape.generated.cs` and `docs/world-name-registry.md`, in one run from the source
model, then rebuild); never hand-edit those outputs.
