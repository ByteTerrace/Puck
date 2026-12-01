---
name: verification
description: "Verifies Puck changes: landing bar, builds, stale DLLs, flaky tests, GPU/heavy leases, coverage, source-scan or regex laws versus type/compiler enforcement, and writing tests."
---

# Verification

How to show a change works, which binary to run, and how to read a result.
Puck is pre-release ([AGENTS.md](../../../AGENTS.md#puck-is-pre-release)):
verification is running the change, not defending what landed before it.
[Contributing § Verification](../../../docs/development/contributing.md#verification)
describes the suites and the toolchain hazards, and the
[CLI reference](../../../docs/reference/cli.md) owns each verb's flags. When
this file and the code disagree, the code wins. What the owner says in a
session overrides this skill and is written into it in that session.

Three of the owner's rulings in AGENTS.md shape everything below:

- **Test requirements are lifted for the refactoring campaign.** No test,
  suite, coverage target, gate or red-leg proof is required of a change or
  holds one back. Suites, coverage, red legs and focused tests are optional
  tools.
- **Code first, verification after.** A lane builds what it touched and runs
  the checks that read its tree. It boots no World, headless or windowed, so
  every run, look or feel check reaches the lead as a verification request.
  Boots, windowed runs, benchmarks, look critics and broad tests are the lead's
  batch pass over many landed changes.
- **The debug world is not validated now** (AGENTS.md, "Puck's purpose"). Every
  compile, boot, test, sweep and benchmark names a gallery root
  (`worlds/debug/gallery-root.puck` or a variant), a lab under
  `worlds/debug/labs/`, or a test world based on them. A test world whose basis
  is `"debug"` is not run, and every check below that names the debug world is
  held until the owner says otherwise.

## The landing bar

Steps 1 and 2 make a lane ready for a batch. Step 3 governs any test the lane
writes or breaks; running tests is part of readiness only where the brief
names them. Steps 4 and 5 need a windowed World, so the lead's batch pass
reads them once over the merged batch
([orchestration](../orchestration/SKILL.md#land-in-batches)); a lane never
runs them to prove its own change, and never re-runs a check for confidence.
A check beyond the build uses load-independent evidence and only the scenarios
the change reaches.

1. A zero-warning, zero-error Release build of what the change touched
   (`dotnet build <project> -c Release -nodeReuse:false`; a coding lane never
   builds `Puck.slnx`, and the integration lane builds it when the merge reaches
   shared projects), on the lane's head with the integration branch's
   current tip merged in. A build or check that passed before the integration
   branch moved says nothing about the merged head: merge the tip, then build
   and run again.
2. The checks that read the tree on that merged head (`puck compile
   --validate`, schema and shader checks, or the verb's own output for a tool
   change). The change seen running (a console answer, a count, a log line, a
   look, a feel) goes to the lead as a verification request, with what to run
   and what decides it ([delegate](../delegate/SKILL.md#build-and-run)). The
   commit body says what you ran.
3. Tests kept honest: write one only where running cannot show the behavior and
   it will outlive the next rewrite; a test the change breaks is updated or
   deleted in the same change (a refactor deletes one that stops compiling).
   Run a test you wrote, once, to see it pass; other tests the change reaches
   are the batch pass's unless the brief names them.
4. Frame time held, for a change that reaches the running World (simulation,
   presentation, physics, rendering, addons, world documents): each bar device
   holds the frame bar at its own highest quality (AGENTS.md, "The bars"), and
   that is the owner's floor, not a goal. The budgets are 16.7 ms (60 FPS) for
   the RTX 4070 at 2560 by 1440 and the RTX 2060 at 1920 by 1080, and 22.2 ms
   (45 FPS) for the Steam Deck at its own panel in its native configuration.
   Until the other devices are tested, the bar read on the lead machine is the
   RTX 4070 at 2560 by 1440 against 16.7 ms.
   - A frame-bar verdict comes only from a real-time route played in motion:
     `puck benchmark` with a `--world` and a `--route` that world carries (a
     lab's, since the gallery root has none yet; the debug route once the debug
     world is validated again), in the lead's quiet window once per batch. It
     never comes from `puck sweep --tour`, whose lockstep and held captures make
     [no frame-time reading](../../../docs/plans/benchmark.md#why-the-tour-is-slow-and-static).
   - The verdict names the device, the size, the backend and the topology it
     measured, and covers nothing else. `puck benchmark` opens each device's
     frame-bar size (`--frame-bar`, from the device profile) and `bench frames`
     that size by default; on the 4070 a reading at another `--width` and
     `--height`, or from `bench startup` (which keeps 1280 by 720, since it
     times boot), is not a bar reading. The remote topology is read by `puck
     benchmark --remote local` (or the standing set's `remote` leg) against a
     listening World on the same machine; the debug world's delivery to it is
     still refused, by name
     ([open items](../../../docs/plans/open-items.md#the-benchmark)).
   - A coding lane has no GPU leg, so its commit body names the workload its
     change adds (the area to walk, the `player.move` in a `world.at` script)
     for the batch's route.
   - The frame bar decides the batch's fix work, not whether a change lands: a
     frame over its device's budget that a change caused goes to a fix lane,
     and the culprit is bisected out, whatever else passed. A reported speed-up
     is measured in frame time, never inferred from one phase: a tick that fell
     by three quarters can still be several frames late.
   - A reading at 7 to 8 FPS whatever the load, with the GPU idle and `wait` or
     `begin` near 100 ms, is the compositor's fallback for a powered-off
     display, not the frame
     ([the hazard](../../../docs/development/contributing.md#hardware-and-toolchain-cautions));
     `world.gpu-timing timeline` shows where the queue's work and its idle gaps
     fall.
5. The player's body seen, for a change that reaches what draws bodies (stamps,
   clips, fades, cameras, portals): the lead patrols the area in a windowed
   World with its bakes settled (`world.patrol <x0> <z0> <x1> <z1> <step>`,
   then `world.wait until <tick>` and `world.patrol`). The patrol poses body 0
   at each point of the grid, picks the centre of the third-person view
   (`world.view.pick primary 0.5 0.5` names `body=0`), and flags `OFF BODY` and
   `STALL` points. `[world.straddle: ...]` in the log names every body drawn
   clipped at a door. A body that vanishes away from any portal turns the batch
   red. The coding lane names the area to patrol.

Gates, parity, canaries, counters, baselines and `puck laws prove` are tools to
use when they pay for themselves, never preconditions. Which review a change
gets, and when, is
[review-passes](../review-passes/SKILL.md#when-a-lane-gets-a-review)'s, and no
review blocks a landing.

### Running `puck test`

`puck test` boots a World, so it is the lead's:
`puck test <source> --filter '<test-name-or-glob>' --reproduce --jobs 1`.
Repeat `--filter` for alternatives; generated world names and authored test
names both match, and the verb reports the skipped count. The same selection
governs `--record` and `--compare`. The lead runs full suites once per batch.
`puck sweep` does not run while the debug world is not validated: its only
plan, `worlds/debug/sweep.json`, runs the debug world's tools and its
`worlds/debug/*-tests.puck` scenarios whatever `--world` names, so no sweep
exists for the gallery until a gallery plan does.

A change to simulation state stays deterministic. `puck test --reproduce` shows
recorded input reproduces every authority from its checkpoint in the same
worker, including per-tick authoritative hashes, final machine cores and
canonical exports. A differing trace names its first sampled tick and instance.
The authoritative hash folds arena rows from digests cached by `RowVersion`, so
`--reproduce` also checks every replayed tick, and the first `--workers` count
every recorded tick, against a full recompute, and every authority hash samples
one row and one segment of the cache (`[world.state.hash: stale digest ...]`,
which fails a probed leg). `differs from its full recompute in Arena` or a stale
digest means a write changed a row without moving its version, or a refold left
its segment stale; move the version at that write rather than widening the
recompute. Body continuations encode every fold; nothing caches them. Use the
test preparation and work counts beside wall time when measuring it on a shared
machine; build-lease waits are contention, and exported authority ticks exclude
the extra shutdown ticks.

`puck test` keeps a worker process alive across its scenarios and boots every
scenario in a fresh native host with its own state directory: no scenario
inherits an arena, rule latch, session allocator or input producer from the one
before it, and no document comparison decides what to share. The process's first
boot pays the one-time start-up that later boots skip, which is what the warm
worker saves. Never rewrite singleton lifetimes to reuse a provider: that
changes captive-dependency validation, caller-owned instance disposal and
child-scope singleton identity. Arbitrary factories and extensions require the
native container. `WorldTestHostLawTests` preserves the three native-container
witnesses. `TestCommandLawTests.EveryScenarioStartsPristineInItsOwnHost` checks
one host boot per scenario, replay, and that equal scenarios in one worker export
equal bytes.

`--reproduce` restores each probe's starting checkpoint into the same authority
(`WorldPersistence.RestoreReplayStart`). Drive grants and presentation clock
seeds are rebound before the restore delivers to attached sinks, and the restore
rebuilds geometry and population when the run edited their configuration.
Checkpoint restoration discards replay-only departure rollback bodies: a
committed departure otherwise keeps its source-scoped transfer id and falsely
refuses the replay as a duplicate. Session epochs reset only in this replay-start
path; a live load preserves retired epochs. A population restore rebuilds the
`placement:<id>` table from the restored entries (`WorldPopulation.Restore`),
so a companion that left with its owner after the checkpoint is named again.
The replay reads a copy of the account as it stood when its probe started. A
traveller always lands as the projection it carried
(`WorldTransferEscrow.ArrivingProfile`), so a destination never writes an owned
identity a seat at home also holds: such a write reaches home's state with no
input home recorded, and home's replay diverges in `BodyActionState` and
`BodyContinuation` on the seat that stayed. Home takes the traveller's writes
through its adoption when it returns (`AdoptHomeProfiles`).

The default bounds concurrent workers at two (one on fewer than four logical
CPUs); a run beside heavy work passes `--jobs 1`.
Workers share the per-user device caches. `puck test --cache-dir <scratch-root>`
redirects only those worker caches (reuse that root across a lane's paired runs):
the `puck test` process itself still persists compiles to the per-user
`compilations` directory (`WorldsRoot.Start`), so the compile, compiled-world and
mesh caches stay per-user until [that open item](../../../docs/plans/open-items.md#test-runner-and-replay) lands.
An ordinary scheduled boot has no replay probe or `reproduction.json`; a fresh-process
hash comparison runs `puck test --reproduce` in a separate worker so its proof actually
compares the recorded ticks.

An interrupted run with completed preparation under `--keep` leaves runnable
generated documents. For a self-contained scenario prepared from the head being
verified, let the preparing process exit, then run `puck test
<kept>/generated/<scenario>/<source>.world.json --reproduce --jobs 1`. This uses
the same schedule and verdicts without retaining source preparation beside the
worker; keep the whole scenario directory for its companion documents and
assets. Use the authored source for tests with sibling-world expectations:
`TestWorld.ForDocument` does not carry `WorldTestForeign` metadata, whereas
`TestCommand.TryGenerateWorlds` does. Generated documents remain scratch output.

Each leg's `timing.json` separates boot, arming, authored time, export and replay;
export is included in authored time. `firstTickMilliseconds` measures the authored
phase through its first completed tick, including host-service startup on a fresh
boot. Read it beside the tick count before calling a short scenario's cost fixed.

When profiling a sweep, sample the coordinator and the simultaneous sum of its
descendants' working sets; report private bytes separately. Do not add individual
process peaks that occurred at different times. Record the full run's world count,
authority ticks, host boots and wall time, and compare all exports and manifests when
changing only the runner. Preparation can dominate coordinator memory: staged
roots used once must not retain a composed image and a scalar-origin snapshot.
Generated test compiles share persisted entries but use a source-local memory cache,
so the process-wide cache cannot retain every staged test's bytes.
Shared imports keep their origins for correct path relocation. Logs stream to
disk, and verdict reading holds only the current world's export. Replay captures
external inputs; it checks deterministic continuation from those inputs, rather
than sampling external sources twice. Keep nondeterministic negative controls in
scratch worlds, never in engine simulation logic.

### Coverage

The owner's coverage target is suspended with the other test requirements
([AGENTS.md](../../../AGENTS.md#puck-is-pre-release)). The `coverage` job in
`azure.yml` still reports on every push to `main`, outside what deploy waits
for, and a red result is not a stop. The standing target, when the owner
restores it: the smallest set of tests that reaches 100% line coverage of live
`src/` from the CPU suites (`puck artifacts coverage`), plus a short keep-list
of invariant tests the owner approves. Dead internals, duplicates and ledgers
that nothing reaches are deleted, not tested; a product capability that nothing
calls yet is wired in, not deleted ("Unreached" is not "unwanted", AGENTS.md).

Code only real hardware reaches (a GPU, or a session's real mouse and
foreground window) goes, as a thin seam of hardware calls whose decisions are
tested apart, in `build/CoverageHardwareOnly.txt`, the one exclusion list. To
see a suite's coverage locally, run it as
`dotnet <suite>.dll --filter-not-trait Category=Gpu --coverage --coverage-output-format cobertura --coverage-output <dir>/<suite>.cobertura.xml --coverage-settings build/CodeCoverage.config`
and merge with `puck artifacts coverage --results <dir>`. A line counts where a
sequence point starts: a branch body, a lambda body on a line of its own and a
switch-expression arm are lines of their own, and a method ending in a
null-conditional call (`x?.M();`) or returning from inside a `foreach` can
leave its closing brace unhit. Code that keeps its device work in a listed file
reaches it from the CPU side through one expression (a conditional or `&&` over
a helper there), not a guarded statement.

## Readings and measurement

Every reading (a timing, a count, a capture, a memory figure) names the window
it was taken in and whether the world was settled (the owner's ruling). This
section owns the definition of settled; every other page links here. A world
is settled when:

- its bakes are done (the `[sdf.mesh-bake] done` line has printed);
- every residency has landed (`world.residency` reads `all-landed`);
- the shade programs are specialized (`world.shaders.tier` shows no program
  `compiling`);
- the lighting has converged (`SdfMeshIrradiance.MeasurementPending`, the
  answer the edit loop's `lit` stage reads too): nothing left to trace or
  relight and no history fill owed, or, under a lighting that moves faster
  than the volume settles (a day clock, a star crossing the lighting grid),
  its geometry settled and its relight within its age bound
  ([what counts as a lighting change](../rendering/references/mesh-gi.md#what-counts-as-a-lighting-change));
- the GPU clock is at speed (`world.gpu-timing`'s `gpu-clock:` line).

A reading taken before all of these hold is marked partial and names what was
still moving. Timing, capture and memory readings are never compared
across windows or across settled states: a before-and-after pair comes from one
window, both settled. A deterministic, load-independent count may be compared
across builds and runs when both sides were taken at the same settled state
with the same endpoints; that is how the counter comparisons below work.
The World's one `settled` answer (`WorldMeasurementState`, implementing
`IMeasurementState`) computes those five conditions and stamps `host.frames`,
`world.gpu-timing`, `world.probe`, captures and `world.benchmark` readings
`settled` or `partial(<what is still moving>)`.

A comparison also holds everything else fixed: the same document, camera,
resolution, quality settings
([graphics options](../../../src/Puck.World/README.md#graphics-options)),
backend and build configuration before and after, reported with the result.

Judge a performance change by code, disassembly and load-independent counts;
counts are what a lane lands on. Wall-clock and GPU timing are evidence read
beside those counts, never alone, and run on a quiet machine: the lead keeps
every agent's builds, tests and GPU legs off the machine while one runs
([the rule](../../../docs/decisions/rendering.md#the-pipeline-foundation)). The
owner's frame-time floor (landing bar step 4) is the one wall-clock reading that
decides the batch's fix work, and it is read on the benchmark route in the
lead's quiet window; it does not hold a landing back. The tools that read the
counts are in
[contributing](../../../docs/development/contributing.md#performance-changes).

A change that is not about performance still owes a cost check when it puts
work on a per-tick or per-frame path (delivery, disclosure, snapshot, rule
evaluation, a recorder): the running world's allocated bytes and the counts of
the work it adds per tick, from a headless boot. The lane names the path in
its hand-back as a verification request and the lead reads them. The comparison
with the previous tip is the batch's: its counter sweep reports every counter
that moved more than 10%, and its per-tick allocation reading (`host.frames`'
frame thread allocated bytes per iteration, which the sweep's after-collection
memory signal cannot show) is compared tip against tip
([orchestration](../orchestration/SKILL.md#coding-lanes-and-the-integration-lane)).
A change can pass every correctness check and review while re-serializing a
whole definition every tick; one allocation reading per tick shows it.

### Timing requests

A lane names a timing question in its hand-back, and the lead files it with
`puck measure request`: frozen before and after
World artifacts, given explicit `--before-input-tree` and `--after-input-tree`
roots (or commits, which freeze their whole trees), the bench world, startup,
frames or sweep command, numeric JSON-pointer metrics and `--decides`. `puck
measure list` shows the queue; the lead's `puck measure run` takes quiet once
and drains it with ABAB pairs, reporting median, IQR and paired differences
from those existing measurement harnesses. `bench frames` reads windowed boot
history or selected sweep-tour stops through the existing World launch and
control session; select GPU passes explicitly with `--gpu-pass` and use the
exact `world.gpu-timing` node and pass names. Its full-window check reads the
required sample count from that console answer, and every stop rearms timing so
the previous view cannot supply its samples. Filing uses the same stop and pass
selection as execution and refuses unsupported pointers before freezing. See the
[measurement reference](../../../docs/reference/cli.md#puck-measurequeued-measurement-windows).

Choose a metric that tracks the change. `bench frames`' boot window is fixed in
ticks, so a change that makes a tick cheaper finishes it in fewer frames, and
its one-off boot hitches then weigh more in `boot.frames.avg` and `p99`: a
per-tick cost change is decided on the tick and simulate percentiles of the
same `host.frames` rows (or a headless `bench world` idle tick), never on boot
frame averages. A request freezes builds the harness can still boot: a frozen
build older than the harness's readiness probe can satisfy is refused before
any sample, so file a pair that both pass a plain `bench frames` first. Under
Git Bash, export `MSYS_NO_PATHCONV=1` before `--metric /...`, or MSYS rewrites
the pointer into a Windows path and the request is refused.

A queued World build can outlive a cancelled start. Do not change a checkout's
sources until its build has finished. The artifact resolver checks the source
key after build admission and after compilation, and discards a build if either
check changed; a capture run must still confirm its implementation through live
counters before accepting measurements.

Retain each prepared `WorldArtifact` lease until its last comparison leg exits.
Stopping a preparation World releases that lease, and other lanes' normal cache
retention can evict the build while a GPU batch queues. Keep builds outside the
GPU hold, and give capture tours a separate bounded leg when frame-budget
sampling and timing would consume their deadline. Preflight console recipes
after integration: memory compaction is `host.memory collect`; renderer-only
probe help is absent in a headless World.

### Settling and counter scope

For settled mesh comparisons, `world.wait bakes` finishes CPU bake and contour
work, and `world.wait ready` finishes renderer startup; neither proves GPU mesh
landing. After route warmup has produced its actual program, pause authority and
use `world.wait residency 20` before the measured interval (the deadline in
seconds is required). The wait finishes the required geometry upload's fence,
without converging lighting or draining changing pose uploads. Pin counter
endpoints to command drains at the first measured tick and lastTick+1, with
opening reads before authored commands; direct paused reads can include extra
presentation work before resume. Arm the presentation observer only for
measured ticks so paused settling frames do not create duplicate samples.
Canopy coverage also needs actual position and image inspection; a matching
replay can faithfully walk outside its intended load. A sweep warms and
measures frame signals with ordinary display-paced presentation; its capture
tour enables lockstep separately. Do not enable still-capture lighting
convergence before a normal frame window: it can relight the complete probe set
every frame and exhaust the call before any signal is read.

For per-tick headless counter comparisons, check the counter's scope first.
`FixedStaticContactWork.Process` sums every solver in the process, whereas the
registered rule counters belong to the boot server. `world.rate pause` pauses
only the boot instance; neighboring worlds keep ticking. List them with
`world.instance.status` and pause each through `world.rate pause instance:<name>`
before the measured interval when comparing only the boot world's work. Use
`world.at` for identical counter endpoints in both builds and compare deltas,
not totals that include neighboring worlds' earlier work.

## A look change

A change to how a place looks is verified against
[the visual bar](../../../docs/game/art/README.md#the-visual-bar), not by "it
renders": no invalid pixels and backend agreement are necessary and never
enough. A look is judged only on a settled scene
([readings](#readings-and-measurement)); a capture taken before is partial and
carries no verdict. Read the scene from the world before judging any pixel:

1. `body.where` (position, facts) and the place guide (`worlds/debug/gallery.md`
   or `<place>.md`) for what stands there and its reference panels.
2. `world.view.pick <x> <y>` over every region of the frame (normalized
   coordinates): it names the placement, prototype and material under a pixel.
   No region is named from its colour or shape: glacier lumps have been read
   as clouds until picks named them.
3. The authored intent: the placement's `.puck` source and its comments, and
   the state that drives it (`world.state`, the day: `world.state day`).
4. The view's treatment: `world.toon`, `world.exposure`, `world.lighting`.
5. Only then judge the capture (`puck_capture_frame`, settled at a held sun for
   a comparison) against the reference panel, heading by heading, and write
   the verdict with the picks that support it.

The lead judges a look change's captures this way against the reference
(AGENTS.md: the leads and the owner are the only judges of a look, since a lane
boots no World). The builder's part is the geometry: `puck mesh preview` shows
the creation's shape on the CPU with no World, and the lane hands the lead the
captures it wants taken as verification requests. A second judge is for a
milestone or a real doubt, when the lead or the brief calls for it
([who judges](../../../docs/game/art/README.md#the-visual-bar)), not a step
every look change passes; then the judge is a reader that did not build the
change (the `look-critic` agent or a fresh `reviewer`) given the captures, the
picks and the reference, never the builder's own account. The probe rule in
AGENTS.md ("Puck's purpose") holds the round limit, the stop at an engine limit
and when a creation that still misses the bar may land; such a verdict stays a
fail. Any other look change that misses the bar (a global lighting retune, a
palette pass) does not land on relative improvement alone.

## Run verbs from your own CLI copy

Build `src/Puck.Cli` in Release in your worktree, copy
`src/Puck.Cli/bin/Release/net11.0/` to a directory only your lane uses
(`<worktree>/.claude/scratch/<lane>-cli/`), and run `dotnet <copy>/Puck.Cli.dll <verb>` from
the worktree root. Never run the globally installed `puck` on PATH: it is
another build of another head. Refresh the copy after a change the CLI reaches
and after every merge of the integration tip: a copy older than the merge
rejects documents that use new schema members, and one that accepts them can
still bake with old evaluator code, so a stale copy's previews show defects the
head does not have. A preview, audit or bake count in a hand-back names the
commit its CLI copy was built from.
A generator verb (`schema`, `registry`, `vocabulary`, `locks`, `baselines`,
`branding`) run without `--check` rewrites the files it owns; `--check` only
reports drift. Restore a fresh worktree once
(`dotnet restore Puck.slnx -nodeReuse:false`) before its first build with
`--no-restore` or `puck references`: both fail on an unrestored tree.
On Windows, refresh the private CLI only after any lease command hosted by that copy has exited: the lease
process itself keeps its loaded DLLs locked while the child build runs. Copy after lease completion, or host
the build lease from another CLI copy.
Copy portable output into a fresh destination, or copy its contents when
refreshing an existing one. PowerShell `Copy-Item <output-directory>
-Destination <existing-directory> -Recurse` nests the output directory and
leaves stale DLLs at the destination root. Check the entry DLL before launch;
publish any queued runner's artifact pointer only after the copy finishes.

When `puck schema` reports missing XML documentation, do not accept the resulting
removal of schema descriptions: on the restricted Windows harness the generator's
XML reader can fail to load files that are present and parseable. Check the files
beside the CLI and rerun under normal file access before checking in output.

A scratch repository for CLI experiments needs its own `Puck.slnx` (and a
`git init`), or the verb silently uses the shared `.claude/leases` and joins
the live queue.

## Boot every World with `--devices none`

The lead boots the Worlds that verify a change (a lane boots none, AGENTS.md).
A World an agent boots passes `--devices none`: the stdin recipe,
a scratch `.puck` world, and a World you drive over MCP, which you start with
the `puck` server's `puck_world_start` (`checkout`: the worktree's absolute
path; it boots the build of your current sources, building it first when no run
has) instead of a hand-written boot line. That tool passes `--devices none`, its own state directory and
`--control`, holds the GPU lease for a windowed World until it exits, and
returns the `processId` to name on every call; `host.log` reads the World's
stderr lines, and `puck_world_stop` ends it and releases the lease. Without
`--devices none` the World opens the owner's pads and reads the owner's
keyboard and mouse through its window, so the owner's presses drive your run. The ruling, what the
flag does and the verbs that pass it themselves are in
[the `puck-world` skill](../puck-world/SKILL.md#an-agents-world-opens-no-physical-device).
Drive a verification World with scripted input only (`player.signal`, `body.*`,
schedule rows); a stderr naming a `[gamepad]` or `[gameinput]` device means the
flag was missed.

`puck_world_start` builds through the checkout's `bin` and `obj` directories and publishes into the
[World build store](../../../docs/reference/cli.md#where-the-world-artifact-is-built) (`CliCheckoutBuildLock`).
Do not overlap that start with another build of projects sharing its dependencies: the compiler can
refuse a locked intermediate DLL (CS2012). Wait for `started` or `refused` before building again;
once started, the World runs from the store and no longer locks the checkout.

## Build before you test

A `git archive <commit> | tar -x` tree (a bisect's or an old commit's) has no
`.git`. The World build key reads such a tree's files from its own disk
(`CheckoutContent`), never through an enclosing repository, so `puck test` run
from the tree builds and reuses that tree's own World. `puck bench world` needs
no build, since it runs the tree's own build in process.

When a brief isolates build outputs with `--artifacts-path`, give semantic
formatting that same closure: set `ArtifactsPath` to its absolute directory and
`UseArtifactsOutput=true` in the environment of `puck format`. Otherwise its
MSBuild query can skip built projects as having an untrustworthy Release closure
because it looks in the default `bin` and `obj` directories.

- A failed build leaves the previous binaries in place, so a test or run after
  it measures old code. Run only after a build that exited 0 following your
  last edit; never pass `--no-build` otherwise.
- The shared Claude and Codex environment sets `MSBUILDDISABLENODEREUSE=1`.
  Keep the hook in all three tools until a probe establishes effective inheritance;
  Antigravity has no project env block. Explicit command overrides still matter.
  Pass `-nodeReuse:false` (or `-nr:false`) to build, msbuild, restore, pack and publish: a reused MSBuild node
  outlives the build and holds memory (`puck host load` counts them as
  `reuseNodes`). Never pass it to `dotnet test`: Microsoft.Testing.Platform
  rejects it (the exact text and exit status vary by version). Build with the flag,
  then run `dotnet test --project <project> --no-build`. The xUnit runner
  selects a focused test with `--filter-method "<fully-qualified-method>"`,
  a class with `--filter-class "<class-or-glob>"`, or a trait with
  `--filter-trait Name=Value`. See the
  [focused test example](../../../docs/development/contributing.md#engine-changes-and-verification-coverage).
  `dotnet run` forwards `-nodeReuse:false` to the application, which can reject it.
  Build separately with that flag, then use `dotnet run --no-build`. A file-based
  app takes no MSBuild switch at all
  ([C# file apps](../../../docs/development/contributing.md#c-file-apps)).
- Do not edit the source tree while a canary, parity or test run reads it.
- Read a command's output and exit status: an exit code of 0 is not a verdict.
- MSBuild rebuilds by file time. A file copied back over a mutant keeps its
  older time, so the build keeps the mutated assembly although `git diff` shows
  the source restored. Commit the fix as WIP before injecting the fault, so the
  injected fault is the only uncommitted edit; then restore it with `git restore
  <file>` (or touch the copied-back file), rebuild,
  and confirm the test host loaded the freshly built assembly, using its
  write time or path or a diagnostic in the output; `git diff` and exit 0 alone
  prove neither. `puck laws prove
  <law> --fix <revision>` proves a law against its fix in its own clone and
  never touches your tree.

A Windows project build intended for a Vulkan run must pass
`-p:PuckShaderSpirvEnabled=true` explicitly, including a private World artifact.
A custom test traversal outside `tests/` needs the same flag because it does not
inherit `tests/Directory.Build.rsp`; a Windows project build otherwise removes
SPIR-V outputs. CPU shader tests use a fake device but
still read the compiled bytecode, so missing fixtures cause failures and can leave
asynchronous package tests waiting. Building both bytecode formats uses no GPU.

## Writing a test

Write one only where running cannot show the behavior and the test will outlive
the next rewrite (landing bar step 3).

Prefer type enforcement when the compiler can hold the contract: a required,
non-null parameter checks every call site, where a law that scans source with a
regular expression misses some. When a scan law misses a real site, replace it
with the type and delete the scan; a law that cannot fail at a real site pins
nothing.

A law over the device-free SDF residency, tables or irradiance volume never waits
for wall time to land background work: the rig builds its fake device on a
`VirtualClock` (`FakeGpuDevice(clock:)`, `UploadModelGpu(clock:)`, `SdfMeshIrradiance.Time`)
and advances it `VirtualClock.Frame` for each frame it drives, so frame counts decide
what the budget, the upload rate and the lighting grants release. A wait for work on
the thread pool (a build, a trace's worker) is `TestLiveness`, in real time.

In xUnit v3, `Assert.Throws`, `Xunit.Record.Exception` and their async forms rethrow
the skip exception, so a test that wraps a call which can skip reports
**Skipped** instead of failing; catch it with `try`/`catch` and assert on it.

The practices that keep a law honest (its own falsifier, a control that changes
one variable, `AllocationWindow`, teardown that waits for workers) are in
[contributing](../../../docs/development/contributing.md#verification-practices).

## The companion custody model check

`CompanionCustodyModelLawTests` (`tests/Puck.World.Protocol.Tests`) is the
executable model of the companion custody protocol
([the specification](../../../docs/plans/companion-redesign.md#8-the-model)). Its
named traces and small scopes run with the ordinary suite; its large scopes
(over about 100,000 states each, several minutes by machine load and a few hundred megabytes in
all) are explicit tests carrying `Category=ModelCheck`:

```text
dotnet test --project tests/Puck.World.Protocol.Tests/Puck.World.Protocol.Tests.csproj -c Release --no-build --explicit on --filter-trait Category=ModelCheck
```

A change to the protocol (the model, its specification, or the engine code that
implements a transition) is made in the model first, and the model check is the
evidence a protocol invariant holds, so use it for a protocol change that
running the engine cannot demonstrate, or when the brief asks. Nothing makes it
a gate while the campaign suspends test requirements. Without `--explicit on`
the filter selects nothing.

The engine's half of that evidence is `CompanionCustodyRefinementLawTests`
(`tests/Puck.World.Server.Tests`, ordinary suite, under a minute): real
authorities run every single-fault schedule while the model follows, and every
peer call or crossing-log append the model does not enable is a failure. When a
change to an engine transition needs the model's evidence, run it beside the
model check (`--filter-class "*CompanionCustodyRefinementLawTests"`); a move it
reports as deferred is a protocol step the engine has not built.

## What uses the GPU

GPU legs are the lead's (AGENTS.md); a lane holds none, and takes `puck lease
heavy` only for a heavy law its brief grants.

GPU work is a windowed or offscreen `Puck.World` run (every verb that starts one takes
the GPU lease through its World launch), and any test run that can select a device law.
Device laws are the test classes marked `[Trait("Category", "Gpu")]`
([device laws](../../../docs/development/contributing.md#device-laws)), in the assemblies of
`HostProcesses.DeviceTestAssemblies`; a full run of one of those suites is GPU work
even though most of it is CPU. Beside another GPU job, run suites with
`--filter-not-trait Category=Gpu`. `puck docs citations` boots `Puck.World`
over `worlds/debug/gallery-root.puck` (headless, then windowed) to read its help
vocabulary, so it is GPU work, run by the lead, unless given `--enumeration <file>`; `puck docs links` only reads files and runs at any
time. A World run with effective `host.presentation: none` uses no GPU.

- One GPU job per GPU at a time; two GPU-bound jobs contend for the device and
  time out. CPU work, builds included, runs beside a GPU job.
- Ask the machine with `puck host load`: it names the process holding the GPU
  (`GPU busy (Puck.World 4242)`) or prints `GPU idle`, and `--watch` prints each
  transition once. It never counts itself. A process search of your own
  (`Get-Process`, `pgrep`, `tasklist | findstr`) matches its own command line:
  exclude its PID before concluding another job is running, and never skip or
  postpone a granted leg on that match alone. `puck host load` names a running
  `Puck.World` as holding the GPU only when its arguments open a device
  (`WorldDevices.OpensDevice`): a headless one (`--headless true`) is not counted,
  and neither holds the lease. Read the process's command line, and let the lease
  (`puck_world_start` waits for it) decide.
- Stop only the processes you started, by the PIDs you recorded.
- A sandboxed process inventory can omit machine-wide jobs, including a lease
  holder visible outside that sandbox. An empty `Get-Process` result there
  does not prove a holder exited; inspect it with machine-wide visibility
  before diagnosing stale metadata. Let `puck lease` own recovery.

A windowed World driven by a stdin script spells its backend `--backend directx` or `--backend vulkan` (`auto` picks), waits for bakes with `world.wait bakes <s>` where `<s>` is 1 to 600, and is stopped by its PID once its readings are in: a windowed World has been seen running long past `--exit-after-seconds`.

### Leases and admission

The [lease reference](../../../docs/reference/cli.md#puck-leaseshared-machine-work)
owns how leases queue, share slots and admit a start against the machine's
memory, disk, GPU and CPU headroom; this section is what an agent does with
them.

- Use the lead's CLI copy's `puck lease gpu --holder <leg> --wait 1200 -- <command...>`
  for one of the lead's GPU legs, and `puck lease heavy --holder <leg> --wait 7200 -- <command...>`
  for a heavy suite: a deep queue can take more than an hour. Run the request
  in the background and keep working. Both accept `--kind Step` for bounded
  focused checks, which selects a small expected peak. `--exclusive` waits for
  every other holder to finish and keeps the lease to itself, for a run that
  must not share the machine (a timing leg; the bench verbs request it
  themselves). `puck lease gpu --cold` says the command boots an empty mesh
  store, whose cold bake peaks far higher.
- A windowed World started with `puck_world_start` takes the same GPU lease
  itself (`holder`: the leg's name) and releases it when `puck_world_stop` ends
  the World or the World exits; `timeoutSeconds` bounds the whole admitted
  start, lease and admission waits included, and the pending stage names what
  it waits for (`waiting for memory headroom: ...`).
- Every World process the CLI starts goes through one launch, `WorldLaunch`,
  which admits the start before taking its lease. A lane never adds a memory
  check or a GPU lease around a verb that boots a World; a wait prints `gate:
  waiting for host capacity before <verb> ...` with a heartbeat, is bounded,
  and refuses the start when it does not return. A start that could never fit
  the machine is refused at once, by name. `puck host load` prints the same
  readings and each profile's expected peak, so read a refusal against it.
- A CPU-heavy test suite started by hand (`dotnet test`, a built test assembly)
  still needs `puck lease heavy`. A focused GPU law with a bounded small fixture
  and no World boot uses `puck lease gpu --kind Step` alone; do not reserve a
  heavy suite's peak for a small device check. Broader GPU suites that also do
  heavy CPU or memory work take both leases.
- Without `--wait` a held lease refuses at once, so a script that runs its next
  step regardless (a boot after a build) must check the lease's exit code, or
  it measures a stale binary. Read a leased command's exit code and its first
  lines, never only a filtered tail: a lease refusal (a missing `--holder`, an
  old protocol) prints once at the top and runs nothing, and a build piped
  through a filter looked finished while it had been refused.
- Sequence the lead's windowed starts and manually started GPU laws. Do not
  queue a heavy or GPU test behind your own pending windowed start: the test
  can reserve its heavy peak while waiting for the GPU, taking headroom the
  World needs. Finish the capture World before queuing the law, or finish the
  law before queuing the World.
- Keep each of the lead's GPU legs within its time box (at most 20 minutes for
  a GPU lease).
- A verb that builds the World (`puck test`, `canary`, `sweep`, `parity`,
  `counters`, `docs citations`) and the MCP start wait for the `build` lease up
  to two hours (`CliLease.DefaultWait`) with the queue position on stderr, and
  the build then has its own thirty-minute limit, so a deep queue is not a
  reason to pass `--world-artifact` or to build privately; the flag is for
  booting a build made some other way.
- `gate` and `affected` hold the heavy lease through each heavy suite, and
  `puck test` holds it whenever it runs more than one world; a single world
  stays unleased. A child of a process that already holds a lease is admitted
  beside its parent's slot, so a run does not wait on itself.
- A GPU lease does not reserve CPU or memory. Parallel headless replay workers
  can starve startup and decoding while no other windowed World owns the GPU.
  Keep such a functional boot separate from a performance comparison: require
  readiness, settled bakes and completed timestamp windows, and record
  concurrent work when a quiet measurement is unavailable.
- The exclusive `.guard` handle proves lease ownership; holder metadata is
  diagnostic, and a Windows reader can leave an exited World's PID in it. Let
  the verb recover; never unlink the guard or infer ownership from the absence
  of a World alone.

Take the heavy lease once per suite run: one `puck test` invocation (or one
suite) per `puck lease heavy` acquisition, never a batch of runs under one hold,
so the queue rotates between lanes. Keep each hold to about 30 minutes; a run
that genuinely needs longer (`--reproduce` with its full recompute) holds it
alone and releases before the next. A script of several runs wraps each run in
its own `puck lease heavy` call.

Focused CPU-only laws with small fixtures can run directly; the heavy lease is
for memory-heavy or broad suite runs, not every invocation of a test assembly.
A whole class of rig laws is a suite run, however it is started: each law of
`SdfWorldPassesLawTests` builds a residency and an irradiance volume on the
fake device, and the class run as one process (`--filter-class` on the test
assembly) holds many gigabytes with no lease to admit it. Name one law by
`--filter-method`, or run the class under `puck lease heavy`.

A timing measurement runs under
`puck lease quiet --holder <lane> --wait 600 --settle 30 -- <command...>`, which
queues a priority reservation, lets current holders finish, drains and holds
heavy, build and GPU, and runs the command once `puck host load`'s readings
show an idle machine for `--settle` seconds; `puck sweep` and Worlds nest inside
it, and `puck measure run` uses the same window for the lead's queued
questions ([quiet](../../../docs/reference/cli.md#puck-lease-quieta-settle-window)).

A copy whose `CliLease.Protocol` is below the lease root's recorded protocol
refuses to queue, naming both protocols: merge the tip, rebuild and refresh the copy.
A lane that raises the protocol never runs its own copy's lease verbs against the
shared root before landing, since that stamps the root and stops every other lane's
copy: it checks against a private root instead, a scratch Git repository holding an
empty `Puck.slnx` (the file the CLI finds its checkout by), run from that directory.

In PowerShell, quote every forwarded colon-bearing switch after `--`
([toolchain caution](../../../docs/development/contributing.md#hardware-and-toolchain-cautions)).
The lease starts its child without a shell, so on Windows a forwarded bare `bash`
resolves through `PATH` to WSL's `bash.exe`, which cannot see `D:/` paths, has no
.NET 11 and exits 127, and only after the queued lease was finally granted.
To hold one lease across several commands, forward Git Bash by its full path
(`"C:/Program Files/Git/usr/bin/bash.exe" <script>`) and run them from the script.

## Flake or failure

Re-run a failed leg once, alone, with nothing else running on the GPU and no
heavy build beside it.

- **Flake:** the first failure was a timeout, a bind or listener wait, a
  readiness wait or a temporary-directory teardown error, and the leg passes
  alone. Report it as a flake with the original failure message.
- **Failure:** the leg fails again, or the first failure was a wrong value: a
  pixel or tile verdict, a state hash, a counted work line, a refusal reason, a
  content assertion, a validation-layer message. Never re-run a wrong value
  hoping for green, whatever ran beside it. If the change meant to move that
  value, update the check; otherwise fix the code.

Before stopping a hung test host or World process, capture its managed stacks
with an existing `dotnet-stack report -p <pid>`. The optional installation is
owner-only [machine setup](../../../docs/development/contributing.md#setting-up-a-machine).

## Checking for a leak

A leak shows as memory that climbs across repetitions of one action, read after
a full collection; a long session is not needed and proves less, since its
working set mixes warm-up, caches and garbage. The owner's method, run by the
lead:

1. Boot one World (windowed for a GPU leak, under `puck lease gpu`, stopped
   within 10 minutes by its PID) and drive it from a stdin script, so every
   repetition is the same and no round trip spaces the cycles.
2. Warm up (`world.wait bakes <s>`, then some ticks), then `host.memory collect`
   as the baseline: a full blocking collection that compacts the large object
   heap, then process working set, private bytes and the managed heap by
   generation.
3. Repeat the cycle 10 to 20 times and run `host.memory collect` every few
   cycles.
4. Compare checkpoints. The managed heap after collection must stay flat. Read
   native growth as private bytes less the GC's committed bytes, so a native
   leak cannot hide behind a falling managed heap; a page-level probe
   (`VirtualQueryEx` over the process, split by private, write-combined and
   mapped pages) separates upload heaps from native heap.
5. A one-off rise over the first cycles that then holds is warm-up, not a leak.
   A rise every cycle is a leak: bisect the cycle by dropping actions from the
   script and repeating, then fix the action's cause. The managed heap read
   between collections shows each action's garbage, which bisects churn the
   same way.
6. Private bytes lag the GC: after a collection the GC reports its freed
   regions released, but the process holds them for a while, so a single
   private reading can sit several GB above the floor. Compare the floor
   across samples, never one reading.
7. Private bytes count the device's own heaps too. NVIDIA's Direct3D 12
   driver maps every device-local allocation into the process as
   write-combined private pages that are never in the working set, and
   charges them to the system commit one for one: a device-local byte costs a
   private byte and a commit byte but no RAM, so the device's peak is part of
   the private-byte peak `puck host load` admits a windowed World against.
   Host-visible buffers are write-combined too, but resident. `host.memory`'s
   walk prints these views as `driver-mapped` with their resident part and
   keeps them out of the host rows; read system memory as the working set.
   The same driver maps its shader disk cache (`NVIDIA/DXCache/*.nvph`)
   whole into every Direct3D 12 process and touches most of it at device
   creation, so a few hundred megabytes to a gigabyte of a windowed World's
   mapped working set is that file's clean pages.
8. Name the native and runtime rows before chasing them. mimalloc keeps a heap and its statistics per thread, so its
   own committed figure trails its arenas by gigabytes and a thread's freed pages go back only on that thread:
   `host.memory`'s `allocator-arenas` reads the arenas by their pages (an arena whose pages are all free still reads
   as unnamed private memory in `private-largest`, a 1 GiB reservation without `,allocator`), `nt-heaps` names
   HeapAlloc's share of runtime-and-driver, and `host.memory names` sums the thousands of small owners (one per
   published mesh payload) that `owners` never lists. A worker that allocates native workspace returns its heap's
   free pages as it goes idle (`MemoryAccount.ReturnThreadMemory`).
9. Attribute managed holders by walking the heap, not by a sampled dump:
   `dotnet-gcdump report` samples a multi-GB heap and its per-type totals do
   not add up to it. A scratch ClrMD program (`Microsoft.Diagnostics.Runtime`
   4.x reads .NET 11; attach with `suspend: true`, since a snapshot of a large
   World fails) that sums live arrays by their referrer chain names the
   holders exactly. A suspended World shows the pause as one long frame in
   `host.frames`, so never attach during a frame-time reading.

## Branches

`git log A..B` lists commits reachable from B and not from A. It says nothing
about where B branched or whether A is an ancestor of B: a lane cut from an
older tip and one cut from the current tip can list the same commits. Check a
base with `git merge-base --is-ancestor <base> <head>` and its exit status, and
count how far behind it is with `git rev-list --count <base>..<integration tip>`.

## Tests that create a repository

A test that creates a scratch git repository disables automatic maintenance in
it (`git config maintenance.auto false` and `git config gc.auto 0`). Commands
in the scratch repository start background `git maintenance` or `gc --auto`
that outlives the test, and through alternates or a shared object store it can
prune or repack objects another worktree on the machine still reads.

## Route adjacent work

| Skill | Route there for |
|---|---|
| [`orchestration`](../orchestration/SKILL.md) | Coordinating lanes, landings and machines. |
| [`review-passes`](../review-passes/SKILL.md) | A review pass in either mode, and verifying a review-and-fix pass's fixes. |
| [`maths-laws`](../maths-laws/SKILL.md) | The Maths law suite's tiers and structural completeness. |
| [`gaming-bricks`](../gaming-bricks/SKILL.md) | The emulator suites. |
| [`rendering`](../rendering/SKILL.md) | Captures, parity and GPU counters for render work. |
| [`puck-world`](../puck-world/SKILL.md) | Running `Puck.World`, stdin scripts, replays and `puck test` worlds. |
| [`tooling`](../tooling/SKILL.md) | Host admission, leases and the CLI's build architecture. |
