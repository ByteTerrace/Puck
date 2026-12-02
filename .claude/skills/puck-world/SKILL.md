---
name: puck-world
description: "Maps Puck.World: .puck worlds, rules, grants, console verbs, seat camera feel, pointer sensitivity, extensions, provider projects, the live MCP World. Use to run or verify a World change."
---

# Puck.World

A map of the World: where each part lives, the contracts that bite, and how to
run it. Each project's README is the developer reference; the files under
`references/` hold each subsystem's contracts. When this file and the code
disagree, the code wins and this file is corrected in the same change. Treat
counts and inventories here as snapshots and check them against the tree.

Creation authoring (shapes, profiles, panels, folds, contact tuning) belongs to
`sdf-authoring`; the `.puck` language core to `puck-dsl`; the renderer to
`rendering`.

## Subsystem index

Start here: each row names the reference that holds a subsystem's contracts.

| Working on | Read |
|---|---|
| Document schema, serialization, validators, profiles, capacity constants | [documents.md](references/documents.md) |
| Binding layers, pages, chords, wheels, the binding bar, input modes and patterns | the [`input`](../input/SKILL.md) skill and its [bindings.md](../input/references/bindings.md) |
| Tick order, mutation kinds, journal, undo and redo, rule sugar lowering | [mutations.md](references/mutations.md) |
| Grants, principals, verdicts, budgets, refusals, `world.why` | [authority.md](references/authority.md) |
| `SubmissionEnvelope`, the one queue, completions, echo routing | [ordered-domain.md](references/ordered-domain.md) |
| HUD schema, overlay reservation, bindings, HUD verbs | [hud.md](references/hud.md) |
| Camera rigs, seat control and seat camera feel, pointer sensitivity, layouts, `world.view.*` and `view.override` | [views.md](references/views.md) |
| Boundaries, federation, handoff, crossing logs | [adjacency-and-federation.md](references/adjacency-and-federation.md) |
| `body.engage`, control applications, sitting at a tabletop (board `engage`, `board(pointer, …)` and its seat reads, the board view), machines, a machine's `contentFolders` (shipped and local, which may be absent), `machine.swap`, a folder's local boot default (`folder.json`, `machine.default`, `preferFolderDefault`), the debug world's device row | [engagement.md](references/engagement.md) |
| Join, leave, park, resume | [session-lifecycle.md](references/session-lifecycle.md) |
| The replay tape, verify semantics, `world.history` | [replay.md](references/replay.md) |
| Addon rows, mount transaction, channels, fuel | [addons.md](references/addons.md) |
| Command modules, routing, output contract, screenshots | [console.md](references/console.md) |
| Render validation, stamp capacity, rigid/carry/tether facets | [documents-render.md](references/documents-render.md) |
| Navigation, the tabletop primitive, records and pools | [documents-state.md](references/documents-state.md) |
| Boot-only sections (gravity, portals, simulation rate, references), `basis`/`imports` composition, the validator, serialization, the sculpting library | [documents-composition.md](references/documents-composition.md) |
| How a body's look animates: creation drivers, swings, effectors and look followers, all read in `WorldCreationInstances.PackTransforms` (presentation only); the moth's turning, directional gait and stepping feet are authored there, never in client code | [documents-composition.md](references/documents-composition.md), [sdf-authoring rig](../sdf-authoring/references/rig.md#how-the-moth-moves) |
| Extensions (`IPuckExtension`, `PuckExtensionSet`, installed `extensions/<name>/<name>.dll`), agent participants, the silo, MCP, provider projects, hosting, release | [hosting-and-release.md](references/hosting-and-release.md) |
| `captures`, `schedule`, verdict rows, `puck test` | [schedules-and-tests.md](references/schedules-and-tests.md) |

**Bare-metal hosting.** Puck's own freestanding runtime and platform host are
the target; do not propose hosting stock .NET as a fallback. A missing contract
is porting work in that host or the engine
([the owner's ruling](../../../docs/decisions/runtime-and-delivery.md#the-runtime)).
The archived BareMetal experiment is read-only prior art.

**Host pacing and console holds.** Every boot shape uses `Puck.Launcher.HostLoop`
and the single `WorldSimulation` shell. The live `HostPacing` is shared with
replay stepping: runtime lockstep limits fast-forward to one authority tick per
outer step. Keep the shared console operation on held/no-step iterations and
hosts with no simulation as well as between ticks; ready immediate control work
must progress while simulation submissions and session barriers wait for a tick.
`host.frames` includes an independent tick lane and `steps.shed`; `world.rate
shed` reads the same host-lifetime counter. `host.frames ticks begin` and
`ticks end` bracket a window of the simulation's ticks and echo it as one JSON
object (ticks, rate, shed, tick cost, named tick parts); `puck benchmark` reads
a headless remote authority this way.

## The live world and where proof runs

**One live world.** The debug world, the package `worlds/debug/` (entry
`debug.puck`, basis `stage`), is the only live world. Its painting wing
(`paintings.puck` over `painting-room.puck`, in the gallery hall) opens portals
onto the garden (`garden.puck`) and the night field (`night.puck`); `debug.md` and
`paintings.md` describe the portal demo and its inspection verbs. Every other
world (the island `puck.world.json`, its districts, the games) and their
canary, parity and verdict fixtures are quarantined under `experimental/`: do
not boot, repair or retarget them, and read the references' mentions of them as
prior art
([decision](../../../docs/decisions/engine-design.md#one-live-world-while-the-campaign-runs)).

**Proof runs on the gallery root and the labs, never the debug world.** Until
the owner lifts the ruling (AGENTS.md, "Puck's purpose"), no agent compiles,
validates, boots, benchmarks or tests `worlds/debug/debug.puck` or a test world
with `basis: "debug"`. Proof runs on `worlds/debug/gallery-root.puck`, its
variant roots (`gallery-shell.puck`, `gallery-half.puck`,
`gallery-double.puck`), the labs (`worlds/debug/labs/`) and test worlds based
on those. A new rule or feature is authored in the debug world package, in the
place that uses it, and proved in its lab or a gallery root. A new test fixture
takes the smallest basis its subject needs: the bare `stage`, a lab, or a
gallery root. The boundary is enforced: `build/HeldWorlds.txt` lists
`debug.puck`, and `puck compile --validate` refuses any root other than the
debug world itself whose references reach it, directly or through a document it
reaches, naming the reference and the chain
(`WorldSemanticValidator.ValidateReachedDocuments`). So the gallery roots and
labs reference none of the debug world's showcase places (each one's way back
is the debug world), and a lab links to no world unless crossing is its subject
(the avatar lab, `labs/avatars.puck` and `labs/avatars-visit.puck`). This file
calls the fixtures and tools that need the debug world "held"; they wait for
the ruling to lift. A held fixture keeps
`documentId: "debug"` when it expects the debug world's same-world portals to
stay in its boot instance: another identity can open a second `debug` instance
through a return portal, whose machines the fixture's overrides do not stop.

**Who boots a World.** A delegated lane boots no World, headless or windowed
(AGENTS.md, "Code first, verification after"): it builds what it touched, runs
the checks that only read its tree (`puck compile --validate`), and hands every
run, look or feel check back as a verification request
([delegate](../delegate/SKILL.md#build-and-run)). The lead boots Worlds through
the `puck` MCP server ([below](#the-live-world-is-shared)); a windowed start is
a GPU leg under `puck lease gpu`.

**The debug set's documents.** A boot shows the first authored `views` layout:
the player module's `play` (the seat's chase camera), followed by the stage's
inspection layouts (`three-quarter`, `front`, …) that `view.override layout
<name>` selects. `stage.puck` holds the set's world settings (floor, sun, sky,
air, gravity, bodies, spawn points, inspection cameras) and imports
`player.puck`, which expands the standard player module
(`worlds/standard/player/player.puck`, `player(avatar)`) with the Moth's
contract (`avatars/moth/contract.puck`: her body and her suits, each a form with
its kit tuning, camera offsets and granted actions). The player module owns the
kits, the `suit` register's switch, the chase camera (rig `moth-camera`) and the
play layout; an avatar or suit authors no world setting. Her avatar document
(`avatars/moth/moth.puck`) holds her look rows, gait curves, followers and the
rules that ease her actions' hooks into poses, beside her creations
(`suits.puck`, `body.puck`, `head.puck`). The stamp pool keeps every form a
body's look selectors can choose resident beside the one it wears
(`WorldCreationInstances.Forms.cs`), so a switch composes no program and bakes
nothing; each selectable look costs that much resident geometry, shared where
the forms share parts.

## Live state reads and writes

**Body delivery.** The recipient view supplies the body policy. A publication shares its spatial index, and the federation receiver acknowledges the stamped image it reconstructed. See [body interest and acknowledgements](../../../docs/decisions/worlds-and-federation.md#body-interest-and-acknowledgements).

**The write boundary.** `WorldRecipientView.Admits` decides from declared policy before any
recipient mutation or guard reads state; seats are recipients too. The mutation adapter and shared
guard check live in `Puck.World.Protocol/Protocol/WorldRecipientMutations.cs`; the server's complete
admission, composition, addon bind and typed write doors use that policy. Whole-document load,
reload, reset and undo are authority-only at apply and operator-only on the console.
See [mutations](references/mutations.md). The predicate admits a mutation's declared write
footprint (its rows, their domains, the rows keyed over them, an incoming declaration's names, a
placement's parent chain and dealt templates), never a current member
([decision 3](../../../docs/plans/disclosure.md#3-a-writer-that-cannot-read-a-row-whole-cannot-write-it)).
A recipient's state write into a bound row is validated only as far as the written row reaches,
never against units it does not name ([checkpoint](../../../docs/plans/disclosure.md#bound-write-validation-checkpoint)).
A row's `cellVisibility` reserves per-cell policies even when empty and makes every recipient's
write to the row undisclosed; a public row an observation or a seat writes declares neither it nor
`visibility {}`.

**Durable addon state.** `IWorldAddonHost` stages guest checkpoint decoding before
authority adoption. Persistence, recording and history capture the same live
memory and retained pinned module sources; arming never restarts guests. The silo
recovery tail contains external edits only, never guest-derived mutations. Changed
deployment modules reconcile after old guest memory has recovered under its old
pin. A host epoch timeout freezes the affected authority and refuses a checkpoint
of its incomplete tick; it is not a timing-dependent simulated fault. See
[`WorldAddonRuntime`'s contract](../../../src/Puck.World.Addons/README.md#durable-guest-state).

**The standard is authored, and organized by context** (AGENTS.md, "The Puck
standard is authored"). `worlds/standard/standard.puck` composes the optional
controls and skin; each context's controls, camera and rules live in
`worlds/standard/contexts/` (on foot, piloting, swimming, at a tabletop, at a
terminal). The debug world set (the debug world, the garden, the night field,
the moon) refines the standard in `worlds/debug/set-controls.puck`, and the
debug world's console commands refine that in `worlds/debug/controls.puck`. Avatar tuning and rig animation live in the avatar
document. Authors override rows by id in the importing document's own body, or
replace or omit the package through the composition path; never copy a second
standard into a world. [The package README](../../../worlds/standard/README.md)
owns the import and override examples.

**Replay one scope while the world lives on.** An authored `replays` row names its
document rows, stable body ordinals, input principals, control row and timed
input program. `WorldScopedReplayRuntime` captures its starting arena columns and
body continuations and the rule/interaction latches of compiled writers to those
rows or bodies (plus their rule-group progress), records accepted addressed mutations plus body commands and
intents, and compares every replayed tick with that live recording. It uses
`StateArena.CaptureScope`/`RestoreScope` and `AddRowTo`, and the population's
existing continuation codecs: exporting and reloading cell values alone loses
ring/draw cursors. Its derived tape belongs to the authority checkpoint and
authoritative hash. `replay.scope` is operator read-back and next-tick control;
it never invokes `world.load` or masks other seats. The first completed drive
derives the tape, later drives verify it. Field, vector, timed and pool rows need
a wider continuation boundary and are refused, as do decision rules and undo or
partially owned rule groups. Body-effect ownership walks nested arms, literal body
keys and compiled placement domains. Shared or unbounded live body targets in a
selected continuation are refused; a standalone level rule carries no edge latch.
Scope restoration validates the complete row/body
inventory before mutation; starting images are privately copied and digested.
Persisted tapes must have a complete expected hash sequence or a consistent
active recording, with ordered, scoped inputs. Hot scope observers enumerate
`ScopedReplaySpan`; an inactive scope must allocate zero bytes per steady tick,
and a warmed active scope hash must allocate zero bytes. Keep closure-bearing
rebinding in the slow method after the compiled-array identity check.
Scope rules must read local facts: `physics(quiescent, "<scope>")` restricts
the existing census to that scope's bodies. The second argument can also name a
keyed placement roster (a game station's holodeck chess reads its pieces' rest
as `physics(quiescent, "pieceCode")`); its cell values do not filter
membership. A state row and replay scope sharing that name are ambiguous and
refused. Both selections require rigid bodies to rest uncarried, while the
global `physics(quiescent)` couples a table to unrelated rigid bodies. The
control cells and the open exhibit are in
[replay](references/replay.md#scoped-live-replays).

**A board's tokens can be a holodeck.** `worlds/standard/holodeck.puck` is a
pool of bodies a game materializes while it is shown and releases when it is
not: each body an inhabited placement whose count is a cell over a one-sample
disc (`WorldPlacementInhabit.StandsOneBody`, so `placement:<id>` names it for a
pose or a read, or no body while released), admitted by its pool's one shared
cell (`WorldPlacementInhabit.Pool`, which `WorldPopulation.ReconcileInhabitCounts`
reads as a count of zero while it is zero), so a game shown or put away is one
write through the pool's door (`holodeckShow`), one body is asked for or
released through its own (`holodeckSet`), and a body is posed once it exists
(`holodeckStands`), its pose mark folding in the pool's showing (`holodeckMark`). Every
admission starts its body's producer state from `BodyProducerState.Fresh`
(`WorldPopulation.SeedInhabitantProducer`, `ActivateSimulated`): a checkpoint
carries only active slots, so anything an admission kept from its slot's
earlier occupant would differ after a restore and break `--reproduce`. A
materialized body takes the population's highest free slot, so a pool never
renumbers a fixed-count inhabitant; a world that numbers bodies below a deck
from it keeps that deck at a fixed count (`patienceStationCards(holodeck:
false)`). A game station's chess pieces and cards are the worked pools
([game-station.md](../../../worlds/debug/game-station.md)).

**A look's `transition` plays a form change on screen.** `WorldFormTransition`
(`arrive`, `leave`, `switches`) holds `WorldFormEffect`s; the standard's
`form-transition.puck` chooses their values. The client plays them in one place,
`WorldFormEffects` and `WorldFormPieces`: the stamp pool across a form switch
(`WorldCreationInstances.Transitions.cs`; the outgoing form lingers, drawn
beside the new one, until its leave has played) and the rigid copies across a
body arriving or leaving (`WorldRigidAssets.Transitions.cs`; a departed body
leaves a remnant copy that names no body). Presentation only: seeds come from
the body, nothing reaches state, and a shed piece's bounces read the static
query field (`IWorldStampSource.StaticField`). The renderer side is the
rendering skill's form bands and motes.

**Machines a scenario does not read stand still.** A fixture none of whose
claims reads a machine imports `stopped-machines`
(`worlds/debug/stopped-machines.puck`, which names the gallery's toybox and
rental machines too): every device stays mounted and engageable but the host
does not advance it, so the scenario does not pay for emulating cartridges it
never reads (emulation and continuation hashing are most of such a scenario's
tick cost). A fixture that reads some machines stops the rest by name (the held
`machine-debugger-tests.puck` is the pattern), and a machine added to the debug
world is added to that fragment. A machine that runs only while some state
holds (a rented handheld) authors `runsWhen`, a state condition the tick decides
before the machines step (`WorldTick.GateMachines`), rather than a rule toggling
`running` through a document edit; the held `rentals-tests.puck` reads one start
and stop. A machine that should run only while someone can see or play it
authors `attention { within: <metres>, behind: <metres> }`: the same door
suspends it on every tick no body a human occupies stands within that distance of
a screen that shows it (on the side the screen faces, where `behind` is authored)
and no participant is engaged on one, and resumes it from the state it held
(`WorldTick`'s `MachineAttended`;
[machine hosting](../../../docs/emulation/shared/machine-hosting.md#queued-screen-machine-hosting)).
`machine.state` reads `attention=attended|unattended|none`, and a suspended
machine's `segments` stand still; `machine-attention-tests.puck` reads a walk out
of and back into one's reach. The toybox's decks and the range's televisions
author it, so a check that reads one of them stands a seat's body before its
screen first.

The arena is the live gameplay store. `WorldServer.Definition` holds declarations
and seeds; use `ExportDefinition()` only at an explicit snapshot/edit boundary.
Runtime value readers use `WorldStateReader` bound to the live arena, and
publication carries journal changes without rebuilding document rows. A
client-side sink never holds the server's bound document: it adopts each
delivery through `WorldDocumentStateView.Adopt`, which binds every state-bound
value to the cells that sink was delivered. Rules,
bound addon batches and host cell commands share the grant-checked transaction.
Every untrusted read and delivery checks `WorldStateDisclosure` again; caching
a bound address never caches permission. Responses, deals and tenure are
placement projections. Checkpoints snapshot arena columns directly.

`WorldDisclosureImages` can carry an audience's projection across a holding-only
placement change. The definition records the preceding source and the changed
ordinals. The recipient still has to pass the live row checks, and a projected
placement section is recomposed when its restricted inputs can affect the result.
Placement identity reuses each unchanged row's canonical digest.

A row's image for an audience is read from the store and the audience's mask
alone (`WorldDisclosureImages.Pass`, over the one walk
`WorldStateDisclosure.VisitRow`), through a key only
`WorldDisclosureImages.Audience` makes for a view, and
`WorldDisclosureImages.Reading` is the one door that asks an audience for a
kept mask
([the image invariant](../../../docs/plans/disclosure.md#5-a-delta-is-a-difference-of-views-owned-by-the-stream)).
A steady tick takes a row's digest and builds no image. Inside an open journal
scope the table reads the store as it stands and keeps nothing
(`WorldDisclosureImages.Settled`): a new kept reading owes that guard. A new
input to whether a cell is readable owes a witness in `Reading`, and a new
field on a stored cell owes a line in `StateArena.WriteCell`, which
`DisclosureImageLawTests` checks against what a recipient is handed.

## Diagnostic reports and pins

Scripted camera framing uses `view.recenter [player]` (1-based), which resets
the live orbit and boom and answers without devices. `player.look.recenter` is a
held input binding with no text answer; it is not an operator reset.


`world.debug-view report colliders --json` and `world.debug-view report contacts
--json` are core commands: they run with the view off and in a headless host.
`WorldDiagnostics.BeginReport` captures authority values and a claimed mesh scene;
its worker never reads live server, body or renderer state. `Report` polls for the
overlay; console requests use `TextCommandSession.HoldWhile` and its answer
deadline (five seconds for stdin). A cutoff names `TextAnswerDeadline` and leaves
coverage unknown; completed witnesses can be reused on a later call. Each view
has one outstanding worker. `WorldDiagnosticGeometry.OpensOnto` uses solver
bounds and a certified field interval before scalar reads, without gradient taps.
Coverage is serialized once at the report root; a picked finding carries its own coverage. Unknown coverage is a result, never a clean bill of health. Headless checks
compare the effective analytic colliders and retained support solves with the
authored solid field (attached solids at the carrier pose the solver sampled);
rendered checks additionally require matching retained opaque meshes, and a
headless report lists them under `coverage.excluded`, which leaves coverage
complete, rather than as unknowns. Colliderless bodies are no contacts subject. Dynamic supports and interpolated body poses without an exact
solver witness remain unknown. Rigid contacts retain a loaded manifold point;
snap reach is informational and never a hover tolerance.

Enable `world.debug-view colliders|contacts [focus|pins-only]` for the primary
view. `world.view.pick primary finding <id>` reads a retained causal record
even while its diagnostic view is off or another is active; run `report` first
to populate findings. `primary` resolves to the first seat's rendered instance
(`world` before presentation); explicit instance names and the normalized
`[<view-or-instance>] <x> <y>` pick form work too, and a pick with no view
addresses `primary` (`world.view.panes` names the presented view).
`world.debug-view goto <id>` requests an operator camera pose only. Reports
share stable cause IDs, current measurements, precision budgets, source
stamp/creation/node/operation and tick lifetimes. Changed reports enter
`host.log category world.debug-view.colliders` or `.contacts`, debounced.
See [scene diagnostics](../../../docs/reference/commands.md#scene-diagnostics)
for capture names and current coverage boundaries.

## The live World is shared

The `puck` MCP server is the agents' own debugging instrument (the owner's
ruling): agents fix and improve it as ordinary work, without asking first,
keeping it lean in what it returns and complete in what it reports.

**Reaching a World.** The World the owner pairs in runs the main checkout's
build and sources, not a worktree's. Reach it through the `puck` MCP tools (in
Claude, ToolSearch `select:mcp__puck__puck_adapter,mcp__puck__puck_worlds,mcp__puck__puck_world_start,mcp__puck__puck_world_start_wait,mcp__puck__puck_world_stop,mcp__puck__puck_exec,mcp__puck__puck_capture_frame,mcp__puck__puck_state_vector_write`;
Antigravity names the server `puck_operator` and loads each tool's schema
lazily, [orchestration](../orchestration/SKILL.md#launch-capabilities)).
`puck_worlds` lists the running Worlds; `puck_exec`, `puck_capture_frame` and
`puck_state_vector_write` take a `world` argument (attachment id or process id)
that reaches exactly that World, so name it whenever more than one runs. Reads
and captures change nothing the owner sees; a lane still files its looks and
captures as verification requests, since only the lead and the owner capture to
judge. A mutation (`world.row.set`, `world.reload`,
`body.*`, `player.*`, `view.override`, a `world.window` resize) changes what the
owner sees: make one only when the task allows it, and restore what you
changed. Use the tools before writing a stdin process wrapper.

**Starting a World (the lead).** `puck_world_start` takes `checkout` (the
worktree's absolute path; without it the server boots its own checkout) and
`windowed: true` only for a granted GPU leg. It resolves the World build of the
checkout's current sources from the content-keyed store `puck test` and
`puck canary` use, building it first when no run has built that source state,
so it never boots a binary older than the sources; a failed build refuses the
start with its first errors. Builds of different source states queue on the
machine's `build` lease, and `backend: vulkan` builds with SPIR-V (a separate
build in the store) and passes `--backend vulkan`. The store's build is not the
worktree's `bin/Release`, so no manual build is needed first, and your
`bin/Release` stays free to rebuild while the World runs
([hosting and release](references/hosting-and-release.md)). Finish staging
source files before the start: `WorldArtifactKey` reads Git status as well as
file contents, so staging during the build-lease wait can invalidate the start.
Never hand-write the boot line: the tool passes `--devices none`
([below](#an-agents-world-opens-no-physical-device)), a state directory of its
own and `--control`, and takes and holds the GPU lease for a windowed World.

The call returns `pending` and a `startId` at once; poll `puck_world_start_wait`
with that id and never repeat the start while it is pending. `timeoutSeconds`
bounds the whole admitted start (build and GPU-lease waits included, which queue
limits do not extend), so choose one that covers a cold build under contention.
Each wait defaults to 20 seconds and `timeoutMs` allows up to 120000. A pending
answer names its `stage` (`building`, `host-admission` with the admission's
memory reason, `gpu-lease`, `booting`) with the World's last stderr line in
`output` and `elapsedSeconds` since admission. A cold build continues between
polls and across adapter updates. `cancel: true` on the wait cancels an
unfinished start, while a cancelled poll only ends that poll; session shutdown
cancels starts and stops its Worlds. A completed wait returns the `processId`: name that World on every
call, read its stdout and stderr with `host.log` (below), and end it with
`puck_world_stop`, which refuses any World the adapter did not start. Inspect
the connected tool's schema before using an optional argument, since an older
connected adapter can lack one the checkout's implementation accepts.

Optional start arguments, where advertised:

- `width` and `height` set a windowed start's client size without touching the
  document's `host` block; `frameBar: "auto"` (or a device profile's name)
  opens it at that device's frame-bar size (`render.devices`' `frameBar`). A
  running window changes size and place without a restart: `world.window size
  <w> <h>`, `frame-bar [auto|<profile>]`, `center`, `move <x> <y>`,
  `fullscreen [on|off]`, and a bare `world.window` reads the client size,
  position, monitor and work area
  ([host pacing](../../../docs/reference/hosting.md#host-pacing)).
- `pins: true` on `puck_world_stop` runs `world.pins save` before `quit`, and on
  the next `puck_world_start` of the same document runs `world.pins restore`,
  so a restart keeps the window, levers, camera, held cells, seat registers and
  seat poses.
- `captureTool: "pix"` (windowed Direct3D 12) or `"renderdoc"` attaches a
  capture tool before device creation. `withholdGpu: ["mapped-buffers"]` (or
  `"ray-query"`) creates the device without that optional capability, so the
  path it replaces runs on the same device. `debugLayers: "basic"` (or
  `"full"`) runs under the backend's validation, whose `[vulkan-debug]` and
  `[d3d12-debug]` lines `host.log` reads. All three require windowed. Without
  them, `puck sweep --tour --backend directx --capture-tool pix` with a plan
  that invokes `gpu.capture` after settlement takes a capture.

**Changing the adapter.** A hook installs completed CLI builds through the
launcher's signed local development channel under `.claude/mcp-install`
([CI](../../../docs/development/ci.md)). A persistent front follows activated
builds without reconnecting the client: on a new `puck-build-ready` stamp it
runs that build's own `--prepare-install`, which also installs the stub the
build carries, so the release record, the stub and the next worker come from
one build. Earlier backends keep routing their own Worlds and pending starts
until those end. Rebuild `src/Puck.Cli` to publish an adapter change, then
`puck_adapter` names the answering backend's module id and installed directory.
The main checkout's `.claude/mcp-install` serves every session on the machine,
so a lane proving an adapter change publishes into an install root in its own
worktree (`puck mcp --prepare-install --install-root <worktree>/.claude/mcp-install`)
and runs that front: an unfinished adapter activated in the main checkout
breaks every session's tool results until the stub rolls back. The stub rejects
a payload after three unproven launches and rolls back (the front and its worker
both record health as they start, since a client's probe and connect launch the
front twice); a rejected build stays rejected, `--prepare-install` then answers
`kept …`, and a rebuild publishes a newer one. A worker that dies before it
answers names its exit code and last stderr lines in the call's error. An
install root from before the release record (`state/release-policy.json`)
starts empty and keeps its old version directories, which every prune pass
hashes, so delete that root once every session's front has stopped.

`puck_exec.command` also accepts a newline-separated script: at most 64
nonblank, noncomment lines and 8192 characters total. The entire script reaches
one text session together. Each line waits for the preceding settlement, so
successive Simulation lines apply on adjacent ticks; include `world.wait` to
space them further. Reads see earlier writes. Scripts continue after refusals;
inspect the per-line `commands` array (one-based source `line`, `status`, and
`output` or `data`, plus flags when true; the command text is not echoed, since the
line number names it, and top-level `output` and `data` are omitted on scripts). A
script that ran is a completed call even when a line was refused (an unknown verb
included): its text names each refused line and why, and the aggregate `status` is
`refused`. A result names its `world` (attachment and process id) only when the
call named none. `timeoutMs` covers the entire script. Cancellation discards
queued lines but may leave dispatched changes; inspect before retrying.
Results expose native JSON output as `data` in place of `output`, including each
script line's `data`; null and false fields with documented defaults are omitted,
and `content[0].text` carries a short status so no payload is serialized twice.
`world.at --json` returns the completed tick and arrays of pending and ran lines
with tick, command, status and output. Use `world.at` for absolute ticks or
several commands at the same tick, and a multiline script for an ordered
command/wait/read sequence.

Keep reads lean: a large answer (`world.affordances`, `world.grants`) is narrowed
by `puck_exec`'s own filters, which never change what the command does and apply to every
line's answer: `lines` (one-based ranges such as `1-20,40`), `match` (lines containing a text,
ignoring case), `fields` (keys of `key=value` answers, or property names anywhere in a JSON
answer) and `maxBytes` (a cut ending in an explicit mark, with `truncated` set). `world.view.camera` answers a compact line (`full` for every
field, a key list for chosen ones), `help <prefix>` answers one synopsis line per
verb (`help --full <prefix>` for the whole text), and a sampling loop belongs in
one script rather than one call per sample. `world.view.pick <view> <x> <y>`
holds its call until a rendered frame answers, a paused World included; a view that
renders no frame is refused as unanswered when the call's deadline passes (10 seconds in a piped
session, where the refusal prints on stderr after the `pending` line on stdout), and neither hover nor a hover's
release replaces a waiting pick or erases its answer before the asking call reads it. A command text
with a newline is a script (`commands`, `isError` false); one without is an ordinary command whose refusal is `isError`.

## The model

Everything is data. A versioned JSON document (`puck.world.definition.v1`)
describes what runs; the engine validates, simulates, renders and replays it
deterministically. The world is one bootable experience: durable configuration
is a document field, live operation is a console verb, and there is no
`--flag` mode and no environment-variable surface. **A baked C# constant is the
same violation as a flag:** if different worlds would want the value different
(a sensitivity, clamp, radius, timing, speed, which button arms a mode), it is
a document field in its first commit. Legitimate constants are capacity bounds,
representation and determinism constants, and math.

The console is the control plane: process stdin drives verbs, stdout and stderr
echo results, and the on-screen console is only a mirror of that pipe.

A world is authored in `.puck` source. `Puck.World.Transpiler` (the world
vocabulary, a peer of the cartridge vocabulary over the `Puck.Transpiler` core)
lowers it to the same JSON. `PuckWorldLoader.TryResolveWorld` compiles a
`--world <x>.puck` path in memory through `WorldCompileSession` before composing
and validating it exactly like a JSON boot, and `world.reload` recompiles it
from disk. A world source has no committed JSON beside it; the build compiles it
into its output. Every construct of the world vocabulary is described once in
`src/Puck.World.Transpiler/Vocabulary/`, and `puck vocabulary` generates
[the inventory](../../../docs/reference/world-vocabulary.md) from it.

A rule is a `when` gate, a trigger `mode`, an optional `forEach`, and effect
statements. A deadline is a cell holding a due tick: `schedule` writes it and a
later rule gates on `$tick >=` it (the Moth's `boot-boost-*` and `blink-*` rules
are the live pattern), never a remainder decremented each tick:

```text
state {
  world {
    table armed { "0" = 1 }
    table cooldownEnd { "0" = 0 }
    table stale { "0" = 7 }
  }
}

rule "cooldown-arm" {
  when armed[$each] == 1
  mode: Edge
  forEach: armed
  schedule cooldownEnd[$each] in 2s   // scheduleState: Write of the due tick, folds as UpsertStateCell
}

rule "cooldown-expire" {
  when armed[$each] == 1 and $tick >= cooldownEnd[$each]
  mode: Level
  forEach: armed
  remove stale[$each]                 // removeStateCell: Remove, folds as RemoveStateCell
  armed[$each] = 0
}
```

`puck compile <file> --validate` compiles that source and runs the boot
validator over it. Every effect writes the tick's `StateArena` through the rule
frame and folds into an existing state mutation kind, never a path of its own;
the full effect table is in
[references/mutations.md](references/mutations.md#rule-effect-sugar-puck--state-mutation-kind).
`world.row.set` edits a live document row; it is not the way to author a new
rule. Grammar, units and the compile/lint verbs belong to `puck-dsl`.

## Projects

| Project | Owns |
|---|---|
| `src/Puck.State` (+ `.Generators`, `.Topology`, `.Rules`, `.Search`, `.Vectors`) | The state and rule engine beneath the document, with no world concept: sections, rows, cells, the expression IR, `StateArena`, the rule compiler (the `state` skill) |
| `src/Puck.Physics` | Contact, sweeps, the rigid solver, gravity, navigation, field lattices and the motion-program core that `WorldBody` executes (the `physics` skill) |
| `src/Puck.World.Schema` | What a world is: `WorldDefinition` and its section records, `WorldDefinitionValidator`, serialization, document-embedded wire vocabulary (`PlayerIntent`, `WorldGrant`) |
| `src/Puck.World.Protocol` | What a world says: `WorldCommand`, `WorldMutation`, `SubmissionEnvelope`, `WorldSnapshot`, `IServerLink`, `WorldStateMirror` (every presentation read of state), the adjacency family |
| `src/Puck.Networking` | The wire substrate: `FrameCodec`, `WireReader`/`WireWriter` |
| `src/Puck.World.Server` | The authoritative simulation: `WorldServer` (the tick, the journal), `WorldGrants`, `WorldPopulation`/`WorldBody`, `WorldEngagement`, `WorldReplayTape`, `WorldHistory`, `WorldOutputHub` |
| `src/Puck.World.Console` | Server-side console modules (`world.grant`, `world.row`, `world.state`, `world.wait`, `replay.*`, `world.history`) |
| `src/Puck.World.Addons` | The scripting-guest addon host |
| `src/Puck.World.Machines` | The engine-neutral screen-machine host (`WorldMachineHost`, `WorldMachineCatalog`) |
| `src/Puck.World.Client` | The presentation seam: `WorldClient`, `SeatController`, `WorldSeatBindings` (over `Puck.World.Vocabulary`'s `WorldAffordances`), `WorldCameraRigCompiler`, `WorldFramePresenter`, the stamp pool. References Protocol, never Server |
| `src/Puck.World.Presentation` | The frame's side: the types a produced frame runs (the screen binder, the render root, the audio director, `WorldIterationClock`, `WorldHudBindingResolver`, `WorldRenderProbe`, `WorldDiagnosticOverlay`, the pointer and overlay feeds) and the values the authority publishes for them at each collect (`WorldPresentationFeed`: `WorldTickRecord`, `WorldMachineTable`, `WorldObservationTable`, `WorldDiagnosticCopy`). References Client, never Server, Machines or a backend |
| `src/Puck.World.Vocabulary` | The input vocabulary a world document is validated against (`WorldAffordances`), below Client |
| `src/Puck.World.Transpiler` | The world `.puck` vocabulary: `WorldCompileSession` (the one door into `WorldCompiler`), `Vocabulary/` |
| `src/Puck.World.Authoring` | The embedded content families (`puck.creation.v2` `CreationDocument`/`CreationCanonicalizer`) and the sculpting library |
| `src/Puck.World` | The sole composition root: `Program.cs` (every host flag), `PuckWorldLoader`, audio, the screen binder; it ships no world (the debug world is the package `worlds/debug/`) |
| `src/Puck.World.Silo` | The hosted multi-world silo (Orleans activation lifecycle only; game traffic rides the World's own wire) |
| `src/Puck.World.Browser` | The engine in a browser tab: a `browser-wasm` publish of Schema, State and the `.puck` toolchain |
| `src/Puck.World.AgentBridge`, `.AgentHarness`, `.AgentHarness.Azure`, `.Azure`, `.Embeddings` | Optional extensions (agent participants, Azure resource operations, text embeddings); no base world project references them |

`build/Architecture.props` enforces the layering (`PUCKARCH` diagnostics):
Schema never references Protocol or Server, Server knows nothing about
rendering or input, Client never references Server, and Presentation
references neither Server nor Machines.

**The frame reads what the collect published.** A frame-side type goes in
`Puck.World.Presentation`, where naming `WorldServer`, `WorldPopulation`,
`WorldBody` or a machine host fails the build. What it needs of the authority
is copied once a host step by `WorldPresentationCollect` (the seat post-step
runs it, inside the boundary window) into `WorldPresentationFeed`, and read
from there; a new value a frame needs is a field of `WorldTickRecord`, a
member of `WorldMachinePresentation`, `WorldObservedSession` or
`WorldDiagnosticCopy`, never a closure over the authority wired into
presentation. A console verb that reads machine state reads the boot server's
machine host in the control phase, never through the binder.

## Contracts that bite

**Native capture stays.** Gameplay clips and microphone input are product
capabilities even with no current world caller; the `media` skill lists what
stays ([capture](../media/SKILL.md#contracts-that-bite)).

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
[references/authority.md](references/authority.md)

**A toast narrates a player's own act.** `WorldToastPolicy` decides from the
echo's acting principal: a `Console`-stamped write or grant (stdin, an MCP or
control attachment, a sweep or schedule prelude, a session screen's admission
grants) reports through the console row, stderr and `host.log`, never the
toast. `world.hud toast` reads the toast store in any shape
([HUD](references/hud.md#verbs)).

**Read through the caller's disclosure.** A console read-back reads the
`WorldStateReadView` its acting principal is minted
(`IWorldConsoleAuthority.ReadView`), never `WorldServer.Definition` directly.

**One pipeline for change.** A `WorldMutation` buffers through the ordered
domain, drains FIFO at the tick boundary, composes a candidate, revalidates the
whole document, capacity-checks, swaps atomically, journals and delivers. The
install rebuilds only what the candidate changed: `WorldDocument.InstallKindOf`
answers value, presentation (a creation edit that changes shading alone keeps the
arena, the rules and the population) or full, once per prepared mutation
([what an install rebuilds](../../../src/Puck.World.Server/README.md#what-an-install-rebuilds)).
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
add-a-kind procedure: [references/mutations.md](references/mutations.md).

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
([the live edit path](../../../docs/plans/iteration.md#the-live-edit-path-step-3)).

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
[The authoring loop](../../../docs/plans/iteration/authoring-loop.md) holds the
measurements and the design that joins the two doors.

**An import names; the named file decides what it brings** (a library hands
over its `let`s and templates, a document composes into the importer at load;
[puck-dsl](../puck-dsl/SKILL.md#grammar-that-bites),
[composition](references/documents-composition.md#document-composition-basis-and-imports)).

**A composed console operation is a `commands` row, not a C# verb.** The
owner's ruling: console commands are easy to author and compose for safe
operations, without C# work for each. A document's `commands` section names a
command (`debug.go`), its typed parameters and the console lines it runs; the
registry answers it beside the engine's verbs (`help`, bindings, wheel
sectors, `run <name>`) and `world.reload` swaps the set. It runs each line
under the caller's own principal and session policy, calls only what a binding
may name, and never takes an engine verb's name
([reference](../../../docs/reference/commands.md#document-authored-commands);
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
[state skill](../state/SKILL.md#faults-firings-and-the-one-door) owns the full contract.

**A body's producer stands down and resumes through one door.** One world, many
perspectives ([decision](../../../docs/decisions/play.md#the-game)): a world's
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
[H10](../../../docs/plans/hub-and-saves.md#build-order).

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
([region tapes](../../../docs/rendering/sdf/handbook/queries-and-determinism.md#region-tapes)).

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

## Running it

Everything in this section boots a World, so it is the lead's work; a lane
names the run in a verification request ([who boots a World](#the-live-world-and-where-proof-runs)).

**Test a feature in its lab.** Boot the lab that holds the feature
(`worlds/debug/labs/<lab>.puck`, to be reached through the gallery's level-3 portals;
[the lab book](../../../worlds/debug/labs/README.md) says what each tests and
how to boot it). A lab imports only what its subject needs, so it bakes in
minutes and settles. Composition and seams run on
`worlds/debug/gallery-root.puck`; the whole debug world is booted for
composition, seams and the benchmark route only once the owner lifts the
gallery ruling.

**Drive it.** A World driven call by call is a `puck_world_start` World
([above](#the-live-world-is-shared)). A whole script piped through stdin, with
both streams captured, is this recipe (add `--headless` for no window and no
GPU; a windowed boot is a GPU leg under `puck lease gpu`):

```text
dotnet run --project src/Puck.World -c Release -- --world worlds/debug/gallery-root.puck --devices none --exit-after-seconds N --state-dir <tmp> < script.txt > out.log 2> err.log
```

**Read host iterations.** `host.frames` reads windowed and headless host
iterations. A headless `--unpaced` run takes one fixed tick per iteration, so
`world.wait 1` then `host.frames 1` isolates that tick's simulate time (check
the reported step count; machine-queue backpressure still counts toward it, and
rendered phases are zero). In a paced run the pump can drain a released command
between steps, while `host.frames` reads only completed iterations, so an echo
just before the reading need not belong to that row. Warm the simulation first
when measuring a guest's first write apart from cold boot. A slow iteration's
line ends with `parts=(…)`, the produce and tick parts (`HostFrameWorkPart`)
that took at least half a millisecond. The header's `over <bar> ms: N
intervals, M of work` separates a missed refresh (an interval over the bar with
little work) from a frame-thread overrun (work over the bar).

### An agent's World opens no physical device

The owner's ruling: any World an agent boots passes `--devices none`; a World
the owner asked to play in passes `--devices all` explicitly, and the
`world-devices` hook refuses a boot that names neither. Without the flag a
windowed World opens every physical controller (GameInput, XInput, HID pads)
and keeps reading them while its window is in the background, so the owner's
pad presses would drive an agent's test World. Focus gating is rejected: the
owner's whole-desktop feature needs the pad read while another window is in
front, so the default stays `all`, and the choice is the operator's per run,
never a document member (a document must not decide whose hardware a run
reads).

`--devices none` opens no pad, registers no gamepad manager, arbiter or
capture, and drops every OS key, text and pointer event before a seat sees it
(`WorldWindowInputFilters.ConsumesEveryEvent`); a framed desktop screen claims
no system-wide hotkey (`WorldSourcePassthrough.ClaimsSystemChord`). stdin, the
console, `player.signal`, `body.*`, schedule rows and MCP still drive the World.
The boot prints `[world.host] physical input devices are off` on stderr; a
`[gamepad]` or `[gameinput]` line means the flag was missed. A headless or
offscreen boot opens no device either way. Every World a verb or
`puck_world_start` boots passes the flag through the one launch
(`WorldLaunchRequest.CommandLine`), which also takes the GPU lease for a
windowed or offscreen World. Never inject real input to check the flag: the
owner may be holding the pad.

A World the owner plays in (`.claude/launch.json`'s `debug-world`, which passes
`--devices all`) boots from the main checkout synced to the integration tip,
never a worktree: local, uncommitted content such as the commercial ROMs under
`roms/` that the devices' `contentFolders` name lives only there, and a
worktree boot falls back to the committed test cartridges.

### Habits that keep a run honest

- **The edit loop is hot reload.** The owner's C# loop runs the World under
  `dotnet watch` with the edited projects unoptimized
  (`--property:PuckHotReload=Puck.World.Client`, comma-separated; never `-p:`,
  which `dotnet watch` reads as `--project`): a body edit applies in under a
  second and prints `[world.hot-reload] applied revision N`, a rude edit
  rebuilds and reboots, and an edit to an unlisted project is refused until the
  watch restarts ([edit to running](../../../docs/development/contributing.md#edit-to-running)).
  A cache holding a product of code compares `CodeRevision.Current`
  (`Puck.Abstractions`) or keeps its entries in a `CodeDerivedTable`, and
  derives again when it moved; a persisted product folds
  `CodeRevision.AppliedTo` (over the types it reads) into its identity. A new
  such cache does the same; a raw `ConditionalWeakTable` field fails the build
  (CACHE001) unless it carries `[SideTable(reason)]` for values no code derives. Laws that apply an update call `AppliedCodeUpdate`
  (`tests/Shared`) inside `AppliedCodeUpdateCollection`, which runs alone. A
  verification still boots a fresh World.
- **Build first.** A failed build leaves the previous binaries in place, so a
  run after it exercises old code and shows nothing about the change. A change
  is verified only when the build exits 0 after the last edit and the same
  script, rerun with its own `--state-dir`, shows the behavior. Report what ran
  (build, command, script, what it showed); the commit body carries it.
- **Keep a windowed World's life short.** A windowed World of the debug set holds
  gigabytes of working set, most of it the baked meshes' managed arrays and the
  irradiance scene's hierarchy; read it with `host.memory` (`host.memory
  collect` for the reachable managed part). Part of the private bytes a process
  monitor shows is the device's own heaps mapped into the process
  (write-combined pages with no residency), not system memory. Boot, pose,
  capture and stop in one short batch; tune light values on a headless World or
  with `world.reload` inside a batch, never by holding a World open between
  steps. Arm a whole batch with `world.rate pause`, `world.at` scripts at
  absolute ticks and `world.rate resume`, since the World steps on between
  calls.
- `--exit-after-seconds` of 0 or less disables the auto-exit; absent uses the
  document's `host.exitAfterSeconds`. `--world`
  is required: a package folder (its `manifest.json` names the entry), a
  `.puck` source or a JSON document; without it the boot refuses. `Program.cs` parses the full flag surface;
  host flags are deployment overrides of the document's `host` section.
- `--state-dir <dir>` gives a hermetic state root; parallel runs each need
  their own.
- **Presentation modes** (`host.presentation`): windowed, `offscreen` (GPU
  composition to images, what `puck parity` boots) and `none`
  (`WorldSimulation`, full authority, no GPU, so no capture). The stage
  (`stage.puck`, the basis of the debug world and the gallery roots) authors `Windowed`, so they boot windowed. `--headless`
  (or `--headless true`) forces `none` for one run and `--headless false`
  forces windowed; offscreen is a document's `host.presentation`. Check the
  effective mode, overrides included.
- **Sharing the GPU.** A run whose effective mode is `none` uses no GPU: while
  another session holds the GPU grant for a parity, counters or windowed leg, it
  may run beside that leg with its own `--state-dir`, as may builds and other
  CPU work. Windowed and offscreen runs are GPU work and wait for the grant and
  for room on the GPU: they share it with another working World while its video
  memory is not full (`puck host load` prints `GPU busy` or `GPU idle`). A process
  search of your own matches its own command line, so exclude it before
  concluding another job is running
  ([verification](../verification/SKILL.md#what-uses-the-gpu)).
- **Capture both streams.** Read-back answers land on stdout; refusals,
  narration, boot lines, capture announcements and `[world.mutation: …]`
  echoes land on stderr. A World you did not launch keeps its newest 4096
  lines of both in a ring that `host.log` reads over an attachment, each as
  `#<seq> t<tick> +<seconds>s out|err <line>`, the seconds counted from the
  process's start (`ProcessClock`), so a boot's wait reads as the gap between
  two lines; filter with `category <prefix>`, `text <word>` (quote several
  words), `stream err`, `ticks <from>..<to>`, `since <seq>` and `last <n>`.
- **Narrow a large read.** An MCP result carries 1 MiB, and `world.counters gpu`
  alone passes that in a world with many render-graph instances. Ask with
  `summary`, `node <name>`, `pass <label>` or `counter <prefix>` (they combine;
  [the rendering skill](../rendering/SKILL.md#performance-and-cost) names the
  forms), and a source name (`world.counters state`) for the rest.
- **The drain barrier.** A following immediate verb waits for pending
  simulation traffic, so write-then-read pairs need no polling.
  `world.wait <ticks>` holds the issuing session; a windowed script that reads
  rendered work waits on `world.wait ready <seconds>`, one that reads the baked
  frame (every residency's mesh-path bake done) on `world.wait bakes <seconds>`,
  and one that reads a capture on `world.wait captures <seconds>`. Each form needs its seconds deadline: a
  bare `world.wait ready` is refused as not a tick count, and the script then
  runs on without waiting. End a script with `quit`. Blank lines and `#`
  comments are skipped.
- **Time the edit loop.** `world.iteration` reads every edit loop the World
  has timed (`WorldIterationClock`): the boot from process start, each
  `world.reload` and `world.shaders.reload`, each hot-reload edit (from the
  runtime's application, `CodeRevision.AppliedAt`), and a loop a script begins with
  `world.iteration begin <name>` before its own edit. Each line gives the
  seconds to the first produced frame (`first`, the boot's start), the first
  frame from the edited content (`frame`), every mesh
  drawing its own geometry (`shown`), the bakes settled and resident
  (`meshes`) and the lighting converged (`lit`), then the compiles,
  compositions, root members merged, documents read and validations the edit
  cost. `lit-waits=(…)` splits the wait from `frame` to `lit` by the
  irradiance settling term that held (`SdfMeshIrradiance.SettlingNow`: worker,
  build, owed, refill and the rest), and the boot's line adds `phases=(…)`, the
  process's start marks (`ProcessClock.Mark`) in seconds from its start, so a
  slow start names its phase. A settled loop also prints
  `[world.iteration] …` on stderr. `world.wait iteration <seconds>` waits for
  the latest loop. A change that slows a loop says so with these lines
  ([the iteration plan](../../../docs/plans/iteration.md)).
- **Encoding.** Pin `[Console]::OutputEncoding` and `$OutputEncoding` to UTF-8
  without a BOM (`[System.Text.UTF8Encoding]::new($false)`): a BOM written into
  piped stdin corrupts the first command.
- **Indexing.** `body.*` verbs and `world.grant body:<n>` take the 0-based
  entity index, their `instance:<name>` form included (any body of that
  instance, not only its seats); `player.*` verbs take 1-based seat numbers.
  `world.state [<row> [<key>]] instance:<name>` reads another instance's state
  under that instance's grants (`IWorldConsoleAuthority.TryResolveNamed`).
- **Screenshots arm, they do not capture.** `world.screenshot <path.png>`
  echoes `pending` on stdout; the file is announced on stderr
  (`[capture] … -> <path>`). Fence a frame with `world.wait` before reading it.
  Compare windowed captures by changed-pixel count: outside the tick-exact
  procedure below two are never byte-identical, and inside it stills of one
  tick in fresh Worlds are, but for a 1-level residue on a few pixels.
- **A capture is a settled still unless asked otherwise.** The ordinary capture
  (`world.screenshot`, `puck_capture_frame`) holds presentation and lets
  temporal views converge, so it never shows flicker, ghosting or trails. For
  those, read what the display presented: `puck_capture_frame` with
  `mode: "presented"` and `frames: 8` (optionally a `region`), or
  `world.screenshot <path.png> presented 8`, which report each frame's changed
  pixels and luma change against the one before, and the burst's per-pixel
  luma range with a map; that range count is the flicker instrument
  ([console](references/console.md#settled-stills-and-presented-bursts)).
- **A look judgement states its conditions** (the owner's ruling). A debug-set
  world's day runs (the gallery roots import `day-alone`), its bakes and
  lighting settle while it runs, and its camera follows the body. Before
  comparing captures, pin the time (debug.md's "Time of day" holds the console
  lines) and report it with every capture. Judge only a
  [settled scene](../verification/SKILL.md#readings-and-measurement), and
  mark any earlier capture partial. Read what the camera sees (the `view.override` echo,
  `world.view.camera`, `world.view.pick` on the subject) before naming anything
  in the frame. A reading the console cannot give is a tooling gap, fixed in the
  same work.
- **Patrol an area to see the body.** `world.patrol <x0> <z0> <x1> <z1> <step>
  [yawDegrees|-] [settleTicks] [y|-]` on a windowed World poses body 0 at each grid
  point of its current level (`y` names another level's floor height) and picks the centre of the first seat's rendered view
  (more pixels about it where the centre misses the body). It answers with the tick
  its `world.at` script ends at; `world.wait until <tick>`, then `world.patrol` gives
  a summary and a line per flagged point (`OFF BODY`, `OCCLUDED` by an exhibit, `NO
  ANSWER`, `STALL`), `world.patrol all` every point. A pick names `body=<index>` for a
  body and `placement=<id>` for a placement (a pick answer also names `prototype=` and the
  `materialName=` palette entry). `world.patrol stop` clears every armed
  `world.at` line, not only the patrol's.
- **Capture motion on exact ticks.** `puck motion` does it for the Moth in one
  command, but it boots the debug world (its `motion` layout is
  `studio.puck`'s), so it is held; the procedure under it runs on any World.
  Calls over MCP land wherever the World has stepped to, so a script whose inputs and stills must land on exact ticks
  is armed in one line with `world.at` and waited for with `world.wait until
  <tick>`; `world.lockstep on` makes a windowed World's presentation repeat
  with the ticks, and `view.reseed <body>` beside a `body.pose` restarts its
  gait. Every settled still names its tick and state hashes
  (`[still] … tick= hash= pose= shown=`), and `slots` writes each viewport of a
  multi-camera layout. The procedure and what repeats:
  [tick-exact debug capture](references/schedules-and-tests.md#tick-exact-debug-capture).
- **A denial check needs a control.** Pair it with an actor who holds the grant
  and succeeds, and keep actor and target different (every seat is seeded wide).
  For a fixture whose other player's row is `state:players$other`, inspect
  `world.why peer:1:1 edit state:players$other`; the peer must be admitted and
  must not own that target. Trace the actual ingress-stamped principal too.
- **Pixels are not a replay proof.** `replay.verify` MATCH proves the hashed
  authoritative state trajectory, not the HUD or the image
  ([references/replay.md](references/replay.md)).
- **The benchmark route plays as a player.** `world.benchmark run <route>` plays a `routes` row of the document:
  each chapter a list of places and how to reach them, played by the standard's `walker` seat program through seat
  1's own controls (`WorldSeatDriver`), which reads only what the seat's authority delivered, so the same driver plays
  against a remote authority. A chapter's `pose` step sets the body down at the size it spawns at (the driver sends
  `body.pose size <seat>`, which returns the register `bodies.scale` names to its initial value). A chapter fails,
  naming the kind, the tick and the place, on a stick held while the body goes nowhere or a step out of its path's
  places ([the plan](../../../docs/plans/benchmark.md#the-route-is-places-played-by-an-authored-seat-program-stage-4)).
  Run a lab's own routes (`labs/climbing.puck`'s `climb-wall` and `climb-net`, `labs/tree.puck`'s `tree-walk`), for
  example `puck benchmark --headless --world worlds/debug/labs/tree.puck --route tree-walk`; the debug world's `debug`
  and `seams` routes (`worlds/debug/benchmark-route.puck`) are held.
- **A device profile is data, selected by adapter.** A world's `render.devices` rows (the standard's, in
  `worlds/standard/quality.puck`) each name a device's quality tier, an optional `table` of its own in place of that
  tier's preset (`WorldDeviceProfile.TableIn`), and memory bars. A windowed or offscreen boot selects the row whose
  `match` the adapter's name contains once the device names its adapter, caps the device and host pools at its bars
  before the first frame stages anything (`WorldDeviceProfileState.ApplyAtBoot`, over `MemoryAccount.SetBudget`, which
  only lowers a limit), then writes the table in the loop's next boundary window (`WorldLinkBoundary.Post`: the levers
  are writes to the authority, which the frame may not make) through the `world.quality` levers
  (`IWorldQualityPresets`) by the door `world.device-profile` takes (`WorldDeviceProfileState.Select`), never as a queued
  console line a session hold could delay; a lever command after it overrides it, and `world.device-profile` echoes
  `table=<tier or profile name>` (`pending` while the levers are written). `puck benchmark --profile` sends it before the first chapter, and the run report's
  `profile` and `topology` objects name what applied. No device name or figure is engine code.
- `puck test <source>` boots each `.puck` `test` block headless and prints one
  verdict per line ([references/schedules-and-tests.md](references/schedules-and-tests.md)).
  A scenario is for an invariant that running cannot show: a replay or
  reproduction, an exact fixed-point or timing result, a refusal or atomic
  rollback and its control, an input release barrier, a body or register
  crossing documents, or a rule edge case only a constructed position reaches.
  A feature or exhibit (a lift's schedule, a lever's values, a companion's
  flight, a tool's report) gets no scenario by default, and a brief asks for one
  only by naming its invariant (AGENTS.md lifts test requirements for the
  refactoring campaign); a feature is shown by running it
  ([decision](../../../docs/decisions/engine-design.md#the-debug-world-is-the-engines-instrument)).
  `puck sweep` and `puck benchmark` boot `worlds/debug` unless `--world` names
  another, and `--world` alone is not enough: the default sweep plan,
  `worlds/debug/sweep.json`, runs every `worlds/debug/*-tests.puck` (held
  fixtures among them) and tours `debug.go` stops only the debug world defines,
  so a sweep of a gallery root or a lab also takes a `--plan` written for that
  world, or `--no-scenarios` with only the tools and stops it defines.
  `puck benchmark` without `--route` plays the held standing set (the debug
  route, the moon trip), and no gallery root carries a route, so it takes a
  lab's `--world` and one of that lab's routes. `puck sweep` reads the tools, reports, budgets and counters on a headless
  World (booted with `--paused` before its first tick and held between calls,
  so its ticks repeat), `--tour` (or `--attach <world>`) the rendered signals
  and the capture tour (each still pinned to a named tick, lockstep on,
  framing and reseeding pinned beside the motion with `world.at`, and every
  eventual answer checked), and a new signal or tour stop is a row of
  `worlds/debug/sweep.json`. The walkthrough is route stops: a stop's `route`
  plays a `test` block of the held `worlds/debug/walkthrough-tests.puck` (seat 1's
  controller program, in first person, from a spawn point to an arrival box)
  and its `captures` take a still at each exhibit beside its plaque and its
  prototype's mesh audit; `puck test --reproduce` plays the same block headless
  ([the plan](../../../docs/plans/walkthrough.md)). `--cache-dir` lets fresh owned Worlds share a
  writable lane scratch cache; omitted, it uses the per-user cache. Cache work
  counts are recorded, while exact boot comparisons select cache-independent
  counters. Whatever it could not measure
  (a closed attachment, a spent `--timeout-seconds`, a metric a rule reads that the
  answer lacks) is reported unmeasured and fails the run like red
  ([CLI reference](../../../docs/reference/cli.md#puck-sweepthe-debug-worlds-sweep)).

After an attached sweep tour, check `body.where 0` and `world.rate` before another
reproduction: the tour leaves authority paused and the seat in its final
destination (the night field in the debug plan), rather than the boot world.
An unqualified `body.pose` then moves that destination's body.

`WorldPoseInterpolation` preserves identical snapshot positions exactly and
normalizes identical orientations without blending them. Weighted endpoint sums
can move equal floats as presentation alpha changes; local, neighbour and session
body consumers share this guard so stopped attachments stay still.

Verify game behavior by running the game (`AGENTS.md` rule 3); standalone
runners, record directories and `--validate-*` flags are banned.

A smoke session is the by-hand recipe under [running it](#running-it) with a
short script (`world.status`, `body.where 0`, `world.grants console`) and
`--headless`.

## Limits worth knowing

- Rigid creation copies share one local bake and palette. Each live copy owns one root transform and one draw; articulated creations add only independently moving part slots. Storage grows from the live world, without a fixed registration or per-creation shape budget. Catalog geometry emits only for looks in use, with detail chosen by projected size. The actual render envelope, GPU draw/vertex counters, baked groups and resident bytes describe the cost. Scope depth is 4, screens are unbounded (a residency holds `SdfProgramBuilder.MaxScreenSurfaces` slots for the resident ones) and bounded volumes 64; representation overflow refuses explicitly.
- XInput caps at four pads locally; HID pads are uncapped.
- Inhabitants are numbered from the top of `bodies.capacity` down, the first
  inhabited placement highest (`game-station-deck.puck`'s deck, `shapes.puck`'s `cardBodies`). A rule row keyed
  by body number keeps its keys across a count change only when its placements
  come last, just above the seats' reserve (`worlds/debug/pond.puck`).
- A destination whose frames show another world through a session source boots
  and ticks that world beside it: booting `garden.puck` alone runs the debug
  world too, so a garden boot is held unless it drops those frames, as a
  scenario or measurement that reads none of it does
  (`worlds/debug/garden-tests.puck`).
- The debug world uses the analytic contact provider (`collision.requirements`
  empty). Which primitive collides how (rounded and chamfered boxes,
  superellipsoids, rims and their inward-error bound, oriented bounds) is the
  [physics reference](../../../docs/reference/physics.md#contact-and-rigid-body-kernels)'s;
  which creation shapes contact admits is
  [sdf-authoring's](../sdf-authoring/references/shapes.md#contact-admission); and
  how a relieved, twisted, bent or carved creation collides as its drawn field,
  narrowed to exact pieces away from a carve, is
  [physics'](../physics/SKILL.md#contracts-that-bite).
  So a river's channel is cut with subtractions (`riverChannel`,
  `worlds/standard/water.puck`) and its ground patch away from the channel costs
  no more than a box. The Moth's capsule is set per form (`height` and `radius`
  of each `playerForm` in `worlds/debug/avatars/moth/contract.puck`); an edge's
  step-up clearance is measured at the local touched edge plus its fillet
  ([physics](../../../docs/reference/physics.md)).
- The hall builds a doorway, window or stairwell as a union of boxes around the
  opening, and keeps 2.4 m of headroom over every tread and landing (her height
  plus the 0.3 m step-up raise). `worlds/debug/gallery/building.puck` is the
  worked building, its modules composed per floor under one root frame
  (position, yaw and uniform scale, `worlds/standard/frame.puck`;
  [gallery.md](../../../worlds/debug/gallery.md#the-modules)): a stair in each
  corner of 0.25 m risers, finer toward level 1 where a body shrinks (the
  standard's `switchbackStair` and `spiralStair` kit pieces, one copy a storey),
  slabs holed over each well by `boundsCutAll` (`worlds/standard/bounds.puck`),
  and two glass lifts.
- A kit whose collider differs from the body's last one (a kit `select` by a
  body register: the suit, noclip) steps the body to the nearest pose up its
  axis or along world X or Z where the new volume is not embedded
  (`WorldBody.EscapeEmbedding`), never down: the ordinary solve's shallowest
  push from deep inside a box can be down through the floor. The debug world's
  noclip (`worlds/debug/noclip.puck`) is a collider-less free-flight kit
  selected through the `form` register (suit + 2 × noclip).
- A moving floor is a solid placement scaled by authority-state `sizeBy`, or an attached solid placement riding a body (`attach` plus
  `solid`, analytic provider only); a body grounded on it rides its translation
  and yaw through the same narrowphase and slope test as ordinary contact.
  `motion.groundSnap` follows downward surfaces within an authored reach;
  jump and launch operations release grounding. Each of the gallery's
  lifts moves its car body with a rule that `poseCell`s it along a box topology
  of 1/16 m layers each tick, so its speed and floor stops are exact; one set of
  rules over the cars (`forEach: liftAt`) runs both. A car's platform, cab, doors
  and buttons attach to the car by its placement's name
  (`attach { placement: "lift-car-north" }`), which resolves to the
  body that placement spawned (`WorldPlacementAttach.TryCarrier`), so no row
  holds a body's index and an import ahead of the gallery moves nothing. An
  attachment by `bodyIndex` still names a slot, which tracks population
  capacity and import order: prefer the placement's name wherever the carrier
  is an inhabited placement. The rule's `poseCell` names the building's root as
  its `frame`, so the topology's cells are read in the building's own frame.
- An attached placement can also `respond` to state: the shown prototype and
  its colliders swap while its attachment stays intact. A lift's car doors
  and indicator use this; `inhabit` and `faceSources` still refuse `respond`.
  A response holds up to `WorldResponseCapacity.MaxEntries` entries, its
  holding a set of entries held as machine words (`WorldResponseHolding`), and
  may show an animated creation, which the stamp pool draws while it shows; a row
  that can show one carries no distribution or mirror. Each of the gallery's
  display stations can show every exhibit of the catalog, motion ones included,
  this way (`displayPlacements` in `worlds/debug/shapes.puck`). A game station's
  tokens are bodies instead (`worlds/standard/holodeck.puck`), since a player
  lifts and knocks them.
- A portal face can carry `routes` (`WorldFaceRoutes`): a list of destinations
  and the state cell that chooses one, so a rule's write points the door
  elsewhere without a document edit. The authority's door scan reads the cell
  once a tick and records the route beside the door's closure
  (`WorldPortalClosures.SetRoute`); the crossing, the window's session and the
  counterpart a window fits through all follow that one record
  (`WorldFaceRouting.On`/`To`). A cell naming no entry takes the fallback
  route: the face itself by default (`WorldFaceRoutes.SelfDestination`, a
  mirror: the window observes its own world, sharing that world's one image,
  fits a reflection, and the crossing steps the traveller back out of the
  face), an authored `fallback`, or `closes`. A destination that does not
  resolve, cannot start or refuses falls back to the mirror too
  (`DeclaredSessions`' selves, `ReturnRefusedPortalCrossing`).
  `world.portals` names a routed door's `route=<n>/<count>`. The standard's
  portal module routes a portal by its control panel's `panelChoice`
  (`worlds/standard/portal.puck`, `panel.puck`; gallery.md, "The portals").
- A placement turns about its own up axis with a `turn` facet
  (`WorldPlacementTurn`): `clock`, `rate` and `phase`, each a literal or a
  numeric state binding, give `phase + rate × clock` turns on top of its yaw.
  Nothing integrates it: a clock slot carrying `advance(perSecond:)` turns it
  with no rule a tick, a rate of 0 holds it, and a rule that changes the rate
  rebases the phase in the same write (`phase += (rate − new) × clock`) so the
  angle stays where it stood. The drawn copy turns every frame over the
  presented values (`WorldTurnedPose`, the stamp pool and the rigid copies), a
  solid row's colliders every tick in fixed point
  (`WorldPlacementTurn.YawRadiansAt`, the moving rows
  `WorldPlacementStamp.CollidesLive` names), so a body rides it. A turning row
  carries no distribution, mirror, inhabit, deal, board, pointer, spatial or
  surface facet and parents nothing (`WorldPlacement.HasStaticFrame`).
  `world.turns` reads each turning row's angle. The gallery's twelve
  turntables are the worked example (gallery.md, "Display consoles").
- A placement can carry a pointer surface (`pointer`, `WorldPointerSurface`): a
  rectangle in its frame that a seat's pointer ray maps onto in fixed point, with
  named regions (a list region divides into rows). Rules read it through the
  `$pointer:` operand as they read a `Simulation` screen's face
  ([engagement](references/engagement.md#worldscreenrouteinput--where-a-pointer-hit-on-the-screen-goes)).
  The gallery's display consoles are the worked example: each sweeps the
  contacts on its glass (`forEach: contacts(display-<id>-screen)` with
  `contact(each, region|row, <id>)`), the one door a finger, a pen and a mouse
  click share, so no console reads `pointer(…, press, tap)` beside it and a click
  never answers twice.
- A moving carrier, a solid response swap or a field lattice's step wakes only
  the parked rigid bodies whose bounds, grown by the contact reach (two contact
  skins) and the rigid support probe's travel, meet the box its changed
  colliders or the changed lattice's read bounds cover; an install or a
  half-space wakes every one. A lattice cell no body reads (a store, a solid
  under the analytic provider) wakes nothing. A ride, a door or a flowing
  lattice that lags the tick shows as `world.counters physics.bodies` (and `puck
  bench world`'s `physics.bodies.advances`) per tick far above the idle count
  ([server README](../../../src/Puck.World.Server/README.md)).

## Route adjacent work

| Skill | Route there for |
|---|---|
| `puck-dsl` | `.puck` grammar, modules, units, the compile/lint/format verbs, PUCKnnn diagnostics. |
| `input` | Channels, input modes, timed ingress, input patterns (tap, hold, sequences), bindings and overlays, the always-active plane, devices. |
| `state` | The arena, journal scopes, rule compiler and evaluator, faults, transforms, search, draws and analysis beneath `state`, `rules` and `search`. |
| `physics` | Contact providers and sweeps, the body step, step-up and snap, rigid, tether, gravity, navigation and field-lattice kernels. |
| `media` | Speakers, cues, music, voices and HUD speech, `audio.*` verbs, `capture.*` clips and the recording document. |
| `platform` | Native windows, displays, precision waits, camera and desktop capture services, probes. |
| `sdf-authoring` | Creation shapes, materials and rigs. |
| `rendering` | The renderer and SDF VM the frame source feeds. |
| `gaming-bricks`, `rom-forge` | Emulators behind engaged screens; cartridges. |
| `maths-usage` | Fixed-point primitives on simulation value paths. |
| `verification` | Builds, the private CLI copy, GPU grants and flake-versus-failure. |

## Screen admission refusals

Same-world mirrors use authored Session admission too; they do not bypass disclosure.
The authority's `WorldInstanceHost.SettleScreenSessions` retains a refusal until its source or
document dependencies change. `WorldScreenBinder.ResolveSession` remembers the authority token,
source and refusal so presentation logs it once. `WorldFederationWork.SessionRefusals` counts
actual refused observation requests through the existing `world.counters` federation source.

**The host pump never admits a document for an observation.** A destination a screen, a sky layer,
an adjacency or a followed row starts is read, composed, parsed and validated on the thread pool
(`WorldDocumentAdmissions`, the one door `TryResolveObservedProjection` and
`TryResolveObservedDestination` reach a document through); until it answers, the session opens at a
later settle and the neighbour or leader resolves at a later boundary. A refusal is held, keyed by
the document and instance identity, and dropped once a fact its read recorded moves
(`CompileInputWatch`, notified) or the code revision does, so a refused neighbour is never re-parsed
each wave. A scenario host waits for each admission (`waitsForAdmissions`), since it must reproduce.
`world.counters world.federation` reads `document-admissions`, `document-refusals-held` and
`document-admissions-pending`. `puck compile --validate` on a root admits every document its
references reach the same way (`WorldSemanticValidator.ValidateReachedDocuments`), so a destination
that would refuse at run time fails at check time; a reference to a document that does not exist is
an authored fallback and passes.
