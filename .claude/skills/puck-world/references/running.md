# Running it

Everything in this page boots a World, so it is the lead's work; a lane
names the run in a verification request ([who boots a World](../SKILL.md#the-live-world-and-where-proof-runs)).
[The skill](../SKILL.md) routes here.

**Test a feature in its lab.** Boot the lab that holds the feature
(`worlds/debug/labs/<lab>.puck`, to be reached through the gallery's level-3 portals;
[the lab book](../../../../worlds/debug/labs/README.md) says what each tests and
how to boot it). A lab imports only what its subject needs, so it bakes in
minutes and settles. Composition and seams run on
`worlds/gallery/gallery.puck`; the whole debug world is booted for
composition, seams and the benchmark route only once the owner lifts the
gallery ruling.

**Drive it.** A World driven call by call is a `puck_world_start` World
([above](../SKILL.md#the-live-world-is-shared)). A whole script piped through stdin, with
both streams captured, is this recipe (add `--headless` for no window and no
GPU; a windowed boot is a GPU leg under `puck lease gpu`):

```text
dotnet run --project src/Puck.World -c Release -- --world worlds/gallery/gallery.puck --devices none --exit-after-seconds N --state-dir <tmp> < script.txt > out.log 2> err.log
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

## An agent's World opens no physical device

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

## Habits that keep a run honest

- **The edit loop is hot reload.** The owner's C# loop runs the World under
  `dotnet watch` with the edited projects unoptimized
  (`--property:PuckHotReload=Puck.World.Client`, comma-separated; never `-p:`,
  which `dotnet watch` reads as `--project`): a body edit applies in under a
  second and prints `[world.hot-reload] applied revision N`, a rude edit
  rebuilds and reboots, and an edit to an unlisted project is refused until the
  watch restarts ([edit to running](../../../../docs/development/contributing.md#edit-to-running)).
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
  (`WorldSimulation`, full authority, no GPU, so no capture). The debug
  set (`set.puck`, under the debug world, the labs and the gallery roots) authors `Windowed`, so they boot windowed. `--headless`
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
  ([verification](../../verification/SKILL.md#what-uses-the-gpu)).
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
  [the rendering skill](../../rendering/SKILL.md#performance-and-cost) names the
  forms), and a source name (`world.counters state`) for the rest. A text
  `world.counters gpu` and `world.gpu-timing` already fold what did nothing (a
  node with no completed submission, a skipped or all-zero pass, a stale,
  unmeasured or refused timing) into one closing `idle: …` count line; add `all`
  to list every node and pass, or name a node to see it whole. `--json` never
  folds.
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
  ([the iteration plan](../../../../docs/plans/iteration.md)).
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
  ([console](console.md#settled-stills-and-presented-bursts)).
- **A look judgement states its conditions** (the owner's ruling). A debug-set
  world's day runs (the gallery roots import `day-alone`), its bakes and
  lighting settle while it runs, and its camera follows the body. Before
  comparing captures, pin the time (debug.md's "Time of day" holds the console
  lines) and report it with every capture. Judge only a
  [settled scene](../../verification/SKILL.md#readings-and-measurement), and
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
  command, but it needs a world that authors a `motion` layout (the old debug world's
  was prior art in `experimental/debug-world/studio.puck`), and no live world does yet; the
  procedure under it runs on any World.
  Calls over MCP land wherever the World has stepped to, so a script whose inputs and stills must land on exact ticks
  is armed in one line with `world.at` and waited for with `world.wait until
  <tick>`; `world.lockstep on` makes a windowed World's presentation repeat
  with the ticks, and `view.reseed <body>` beside a `body.pose` restarts its
  gait. Every settled still names its tick and state hashes
  (`[still] … tick= hash= pose= shown=`), and `slots` writes each viewport of a
  multi-camera layout. The procedure and what repeats:
  [tick-exact debug capture](schedules-and-tests.md#tick-exact-debug-capture).
- **A denial check needs a control.** Pair it with an actor who holds the grant
  and succeeds, and keep actor and target different (every seat is seeded wide).
  For a fixture whose other player's row is `state:players$other`, inspect
  `world.why peer:1:1 edit state:players$other`; the peer must be admitted and
  must not own that target. Trace the actual ingress-stamped principal too.
- **Pixels are not a replay proof.** `replay.verify` MATCH proves the hashed
  authoritative state trajectory, not the HUD or the image
  ([replay.md](replay.md)).
- **The benchmark route plays as a player.** `world.benchmark run <route>` plays a `routes` row of the document:
  each chapter a list of places and how to reach them, played by the standard's `walker` seat program through seat
  1's own controls (`WorldSeatDriver`), which reads only what the seat's authority delivered, so the same driver plays
  against a remote authority. A chapter's `pose` step sets the body down at the size it spawns at (the driver sends
  `body.pose size <seat>`, which returns the register `bodies.scale` names to its initial value). A chapter fails,
  naming the kind, the tick and the place, on a stick held while the body goes nowhere or a step out of its path's
  places ([the plan](../../../../docs/plans/benchmark.md#the-route-is-places-played-by-an-authored-seat-program-stage-4)).
  Run a lab's own routes (`labs/climbing.puck`'s `climb-wall` and `climb-net`, `labs/tree.puck`'s `tree-walk`), for
  example `puck benchmark --headless --world worlds/debug/labs/tree.puck --route tree-walk`; the old debug world's `debug`
  and `seams` routes are prior art in `experimental/debug-world/benchmark-route.puck`.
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
  verdict per line ([schedules-and-tests.md](schedules-and-tests.md)).
  A scenario is for an invariant that running cannot show: a replay or
  reproduction, an exact fixed-point or timing result, a refusal or atomic
  rollback and its control, an input release barrier, a body or register
  crossing documents, or a rule edge case only a constructed position reaches.
  A feature or exhibit (a lift's schedule, a lever's values, a companion's
  flight, a tool's report) gets no scenario by default, and a brief asks for one
  only by naming its invariant (AGENTS.md lifts test requirements for the
  refactoring campaign); a feature is shown by running it
  ([decision](../../../../docs/decisions/engine-design.md#the-debug-world-is-the-engines-instrument)).
  `puck sweep` boots `worlds/debug` unless `--world` names another (`puck benchmark`
  boots `worlds/official`), and `--world` alone is not enough: the default sweep plan,
  `worlds/debug/sweep.json`, drives the fresh debug world's gallery tools, tours its
  `debug.go` stops and runs the gallery's and the labs' `*-tests.puck`, so a sweep of
  another root or a lab also takes a `--plan` written for that world, or
  `--no-scenarios` with only the tools and stops it defines.
  `puck benchmark` without `--route` plays the standing set, the gallery module's
  `gallery-quick` and `gallery` routes, which the official world imports; a lab
  takes its own `--world` and one of its routes. `puck sweep` reads the tools, reports, budgets and counters on a headless
  World (booted with `--paused` before its first tick and held between calls,
  so its ticks repeat), `--tour` (or `--attach <world>`) the rendered signals
  and the capture tour (each still pinned to a named tick, lockstep on,
  framing and reseeding pinned beside the motion with `world.at`, and every
  eventual answer checked), and a new signal or tour stop is a row of
  the plan (`worlds/debug/sweep.json` for the fresh debug world). A walkthrough is route stops: a stop's `route`
  plays a `test` block of a world's `*-tests.puck` (the old debug world's walkthrough,
  prior art in `experimental/debug-world/walkthrough-tests.puck`; seat 1's
  controller program, in first person, from a spawn point to an arrival box)
  and its `captures` take a still at each exhibit beside its plaque and its
  prototype's mesh audit; `puck test --reproduce` plays the same block headless
  ([the plan](../../../../docs/plans/walkthrough.md)). `--cache-dir` lets fresh owned Worlds share a
  writable lane scratch cache; omitted, it uses the per-user cache. Cache work
  counts are recorded, while exact boot comparisons select cache-independent
  counters. Whatever it could not measure
  (a closed attachment, a spent `--timeout-seconds`, a metric a rule reads that the
  answer lacks) is reported unmeasured and fails the run like red
  ([CLI reference](../../../../docs/reference/cli.md#puck-sweepthe-debug-worlds-sweep)).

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
