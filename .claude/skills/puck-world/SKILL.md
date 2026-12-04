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
| Cross-cutting contracts: the acting principal, one pipeline for change, reload as a keyed delta, producers and possession, avatar install, the add-an-authorable-feature checklist | [contracts.md](references/contracts.md) |
| The write boundary, disclosure and delivery, scoped replays, holodeck pools, form transitions, machines that stand still | [live-state.md](references/live-state.md) |
| Booting a World by hand, `--devices none`, run habits, captures, the edit-loop clock, benchmark routes, sweeps | [running.md](references/running.md) |
| Capacities and surprises: bodies, contact, lifts, portal routes, turning rows, pointer surfaces, wake rules | [limits.md](references/limits.md) |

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

**The packages.** The official world, `worlds/official/` (entry
`official.puck`), is the world the release builds and hosts: it stands alone
on the gallery's set and composes the gallery's modules by import
(`building/root.puck`'s `galleryStand`), declares its authority namespace,
seats one to four local players in split screen, sums its own body capacity and
admits networked visitors. The gallery package (`worlds/gallery/`: the
building's modules under `building/`, its set, day, Moth and cartridges) is a
module any world imports and changes. A world never bases on another world: it
composes the modules and makes its own world-level choices (namespace, seats,
bodies, admission, sky, metadata), and a piece it cannot reach is a missing
module export. Only a variant or test of one world bases on it
(`time-field-tests.puck` and `gallery-tests.puck` on `gallery.puck`). The fresh
debug world, `worlds/debug/` (entry `debug.puck`, standing alone on
`../gallery/set`), is a second author's world composing the gallery's modules
and the standard with its own seats, bodies, still-midday sky, exposure and
debug tooling; `worlds/debug/labs/` holds the focused feature labs. The old
debug world and its `basis: "debug"` fixtures (including its painting wing,
garden and night field) sit in `experimental/debug-world/` as reference beside
every other prior-art world under `experimental/`: do not compile, boot, repair
or retarget them, and read the references' mentions of them as prior art
([decision](../../../docs/decisions/engine-design.md#one-live-world-while-the-campaign-runs)).

**Where proof runs.** Proof runs on the fresh debug world
(`worlds/debug/debug.puck`), the gallery package `worlds/gallery` (its entry
`gallery.puck` and variant roots `gallery-shell.puck`, `gallery-half.puck`,
`gallery-double.puck`), the official world `worlds/official`, the moon
package `worlds/moon` (which the debug world links), the labs
(`worlds/debug/labs/`) and test worlds based on those. Nothing in `src/`,
`tests/` or `worlds/` imports from or references `experimental/` (including
`experimental/debug-world/`). A new rule or feature is authored in the package
that owns it (the standard, the gallery, a lab), in the place that uses it, and
proved in its lab, a gallery root or the fresh debug world. A new test fixture
takes the smallest basis its subject needs: the bare `stage`, a lab, or a
gallery root. `build/HeldWorlds.txt` is available whenever a root must be held
out of validation (`WorldSemanticValidator.ValidateReachedDocuments` refuses any
root whose references reach a held document), and is currently empty. Under the
gallery isolation ruling, gallery roots link to no other world for now
(level-3 portals stay mirrors). The fresh debug world links one, the moon
package (`worlds/moon/`, entry `moon.puck`, a world of its own composed from
the standard and the gallery's modules): `worlds/debug/moon-link.puck` shows it
in the sky, stands a door onto its pole, and shares its `day`, a beacon switch
and the sky seam with it. A lab links to no world unless crossing is its
subject (the avatar lab, `labs/avatars.puck` and `labs/avatars-visit.puck`).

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
<name>` selects. Three documents layer the set: `set.puck` holds its world
settings (sun, sky, air, gravity, collision, bodies, pacing) and no character,
ground, spawn point or camera; `labs/stage.puck` is the set on an 18 m
inspection floor seating the Moth, with its centre spawn `stage` and the
inspection cameras, the basis every lab on a floor takes; `stage.puck` adds the
debug world's hero studio over it. A world standing its own site (the gallery
roots, the tree's lab) or seating another character (the avatar lab's home,
with the standard's walker) takes `set.puck` directly, imports its player, and
names its seats' spawn (`bodies.seatSpawns`); the play wheel's Respawn returns
a seat there (`body.pose home`). A world seating the Moth imports the standard
noclip (`worlds/standard/noclip.puck`) and then `player.puck`, in that order so
noclip's kit selector reads before her suits'; `player.puck` expands the
standard player module
(`worlds/standard/player/player.puck`, `player(avatar)`) with the Moth's
contract (`avatars/moth/contract.puck`: her body and her suits, each a form with
its kit tuning, camera offsets and granted actions). The player module owns the
kits, the `suit` register's switch, the chase camera (rig `moth-camera`) and the
play layout; an avatar or suit authors no world setting. Her avatar document
(`avatars/moth/moth.puck`) holds her look rows, gait curves, followers and the
rules that ease her actions' hooks into poses, beside her creations
(`suits.puck`, `body.puck`, `head.puck`). A look selector's `resident` set
names the looks a body wearing one of them keeps resident beside it
(`WorldRowSelector.Resident`, read through
`WorldRowAssignment.ResidentBeside` by the stamp pool,
`WorldCreationInstances.Forms.cs`, and the offline rest scene), so a switch
within the set composes no program and bakes nothing. The engine default keeps
nothing resident: a body wearing a look no set names holds only that creation,
and a switch out of a set registers and bakes the new form then. The player
module opts the avatar's forms in and the companion roster its kinds, so only
the bodies wearing a form pay its resident slots and program, never a chess
piece or a companion for the Moth's suits.

## Live state reads and writes

The write boundary and who may write what, durable addon state, the standard's
organization by context, scoped live replays, holodeck pools, form transitions,
machines a scenario leaves standing still, and disclosure images are in
[live-state.md](references/live-state.md).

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
([the devices rule](references/running.md#an-agents-world-opens-no-physical-device)), a state directory of its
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
- `environment: {"RADV_THREAD_TRACE": "1"}` hands the World driver and
  profiler variables (a RADV thread trace, Mesa and ACO debug switches, Vulkan
  layer settings, AMD profiling); only names under `RADV_`, `ACO_`, `MESA_`,
  `VK_` and `AMD_` pass, and any other is refused.

**Changing the adapter.** Keeping each machine's CLI and MCP installs current
as the code changes is the agents' job, never the owner's (the owner's
ruling): a session that finds its front answering an older protocol or
build after a fresh Release build treats that as a defect in the follow
path below, fixes it at its cause, and never asks the owner to approve an
install by hand. Only a Release build of `src/Puck.Cli` in the main checkout
moves the machine's front; a build in a worktree leaves it on the old one,
which is how a front came to answer an older lease protocol than the tree.
So after the integration branch moves, the lead fast-forwards the main
checkout and builds its CLI there, and confirms `puck_adapter` names the new
version. Never activate an install by hand (`--prepare-install` into the main
install root): the permission classifier refuses it, and building in the main
checkout is the supported route. A hook installs completed CLI builds through the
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

The contracts a change breaks without any one subsystem's reference naming them
are in [contracts.md](references/contracts.md): the acting principal and the
refusal path, one pipeline for change and what an install rebuilds, a reload as
a keyed delta and how pins survive it, body producers and possession, claimed
avatars and their one door, field queries that keep their answer on their
owner, and the checklist an authorable feature owes in one change. The rules
that hold everywhere:

- **Determinism** is AGENTS.md rule 4; the simulation rate is a document field
  and a `probes` row on the wall clock never feeds an `axis` binding of a
  reproducible world.
- **Every mutating ingress consults the acting principal**, stamped at ingress;
  a handler reads `context.Principal` and never constructs one.
- **Everything changes through one pipeline**: a `WorldMutation` drains FIFO at
  the tick boundary, revalidates the whole document and swaps atomically.
- **Narrate through the hub**: the server never writes to `System.Console`.
- **Mint generated names through `GeneratedName`**, never by concatenation.

## Running it

Booting a World is the lead's work; a lane names the run in a verification
request. The recipes, habits and verbs are in
[running.md](references/running.md): a lab as the test place, the by-hand stdin
recipe, `host.frames`, the edit-loop clock, settled and presented captures, the
patrol and tick-exact capture procedures, the benchmark route, device profiles,
`puck test` and `puck sweep`. Every World an agent boots passes `--devices none`
(`puck_world_start` does it); the reasoning and the exceptions are under
[an agent's World opens no physical device](references/running.md#an-agents-world-opens-no-physical-device).
The habits that keep a run honest are
[in the same page](references/running.md#habits-that-keep-a-run-honest).
Verify game behavior by running the game (AGENTS.md rule 3); standalone runners,
record directories and `--validate-*` flags are banned.

## Limits worth knowing

Capacities and behaviours an author or a change meets by surprise (body
numbering, the analytic contact provider, doorways and lifts, moving floors,
`respond`, portal `routes`, `turn`, pointer surfaces, wake rules for parked
rigid bodies) are in [limits.md](references/limits.md).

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
