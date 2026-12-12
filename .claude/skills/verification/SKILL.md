---
name: verification
description: "Verifies Puck changes: landing bar, ancestry checks, builds, stale DLLs, flake or failure, GPU/heavy leases, source-scan laws vs compiler enforcement, which CLI to run, tests."
---

# Verification

How to show a change works, which binary to run, and how to read a result. Verification means running the change. [Contributing](../../../docs/development/contributing.md#verification) describes the suites and toolchain hazards, and the [CLI reference](../../../docs/reference/cli.md) owns each verb's flags; where this file and the code disagree, the code wins. Tests are optional tools while test requirements are lifted (AGENTS.md, "The code outranks its tests"). Every compile, boot, test, sweep and benchmark names the fresh debug world, a gallery root, the official world, a lab, or a world based on them, never `experimental/`.

## The landing bar

A lane is ready for a batch after steps 1 and 2. Steps 3 and 4 need a windowed World, so the lead reads them once over the merged batch ([orchestration](../orchestration/SKILL.md#land-in-batches)).

1. A zero-warning, zero-error Release build of what the change touched (`dotnet build <project> -c Release -nodeReuse:false`), on the lane's head with the integration tip merged in. A coding lane never builds `Puck.slnx`.
2. The checks that read the tree on that head (`puck compile --validate`, schema and shader checks, or the verb's own output for a tool change). What must be seen running goes to the lead as a verification request ([delegate](../delegate/SKILL.md#build-and-run)). The commit body says what ran.
3. **Frame time held**, for a change that reaches the running World. Each device holds its own frame bar (AGENTS.md, "The bars"); until other devices are tested, the lead machine reads the RTX 4070 at 2560×1440 against 16.7 ms.
   - A frame-bar verdict comes only from a real-time route in motion: `puck benchmark` with a `--world` and a `--route` it carries, in the lead's quiet window, never from `puck sweep --tour` (lockstep, [no frame-time reading](../../../docs/plans/benchmark.md#open-build-stages)). It names its device, size, backend and topology, and covers nothing else; on the 4070 a reading at another `--width`/`--height`, or from `bench startup`, is not a bar reading. The remote topology is `puck benchmark --remote local` against a listening World on the same machine.
   - A coding lane names the workload its change adds (the area to walk, the moves to script) for the batch's route.
   - The frame bar decides the batch's fix work, not whether a change lands: a frame over budget that a change caused goes to a fix lane. A speed-up is measured in frame time, never inferred from one phase.
   - A reading of 7 to 8 FPS whatever the load, GPU idle, with `wait` or `begin` near 100 ms, is the compositor's fallback for a powered-off display ([the hazard](../../../docs/development/contributing.md#hardware-and-toolchain-cautions)).
4. **The player's body seen**, for a change that reaches what draws bodies (stamps, clips, fades, cameras, portals): the lead patrols the area in a settled windowed World with `world.patrol <x0> <z0> <x1> <z1> <step>`, which poses body 0 at each grid point, picks the view's centre and flags `OFF BODY` and `STALL`; then `world.wait until <tick>` and `world.patrol` read the results ([running](../puck-world/references/running.md)). `[world.straddle: ...]` names bodies drawn clipped at a door. A body that vanishes away from any portal turns the batch red.

Gates, parity, canaries, counters and baselines are tools to use when they pay, never preconditions, and no review blocks a landing.

`puck test` boots a World, so it is the lead's: `puck test <source> --filter '<name-or-glob>' --reproduce --jobs 1`. The worker model, replay restore, `--keep` and the suspended coverage target are in [test-running.md](references/test-running.md#running-puck-test).

## Readings and measurement

Every reading names its window and whether the world was settled. This section owns the definition of settled. A world is settled when:

- its bakes are done (`[sdf.mesh-bake] done` has printed);
- every residency has landed (`world.residency` reads `all-landed`);
- the shade programs are specialized (`world.shaders.tier` shows nothing `compiling`);
- the lighting has settled (`SdfMeshIrradiance.Readiness.Settled`): under still lighting nothing is owed and the history fill is done; while something moves (a moving lighting: a day clock, a moving star, a keyed sky, read from the lighting each frame; or a camera carrying the probe windows across cells) the owed work it keeps recurring is the steady state while it stays within its bound: the relight within the budget's age target per level (`SdfMeshProbeRelight.AgeBoundOf`), and the geometry work a moved window or changed scene owes (trace, refill, unwritten probes, camera samples) no older than the finest level's bound ([lighting changes](../rendering/references/mesh-gi.md#what-counts-as-a-lighting-change));
- the GPU clock is not held (`world.gpu-timing`'s `gpu-clock:` line): `WorldGpuTiming.LowClockReason` judges the last second of adapter readings by the rule a run's adapter summary uses (`AdapterTelemetrySummary.HeldReason`: a clock an application or a tool set, or a low clock while the GPU runs flat out), so a load the GPU keeps up with at the clock its governor chose holds nothing.

`WorldMeasurementState` computes these and stamps readings `settled` or `partial(<what is still moving>)`. It names each reason by kind (`WorldMeasurementReasons`): the World's own work still settling, the GPU clock held (one still rising under full load after an idle paused boot, or one a tool set), and the device's own standing state, owed work past its bound (`moving-relight-behind`, `moving-geometry-behind:`), a frame-bar failure that waiting does not end. A measured `puck benchmark` run warms up on running frames, opens only with the first two clear, and plays over the third stamped PARTIAL, its numbers kept; the close reads the same rule, and DISTURBED is kept for interference. Timing, capture and memory readings are never compared across windows or settled states. A deterministic count may be compared across builds when both sides were taken at the same settled state with the same endpoints.

Every reading carries a `Puck.Hosting.ReadingProvenance` stamp: the commit and whether its inputs were dirty, the distance behind the integration tip, the machine and profile, the foreign load, and settledness; a timing also carries a quiet stamp, `quiet` or `no verdict: shared machine (...)` ([where it prints](../../../docs/reference/cli.md#reading-provenance)). Read the stamp before the number:

- `PARTIAL, no verdict:` and `no verdict:` are no evidence; take it again settled and quiet.
- A timing is quiet only under the machine's quiet reservation: run it under `puck lease quiet`, through `puck measure run`, or in a World started with `puck_world_start`'s `measure: true`, which holds the reservation (and holds back every lane's heavy, build and GPU work) until the World stops. Run `dotnet build-server shutdown` after the last build and before the reading: a resident compiler server (VBCSCompiler) otherwise counts as foreign load. `puck lease quiet` takes `--holder`, and the program after `--` is given by an absolute path.
- A wall time is compared only by `puck measure` ([timing requests](references/timing-requests.md)): alternating paired runs under the quiet lease, partial pairs excluded, two sides refused when their stamps differ in anything but the build, and the spread reported over at least two usable pairs. A single run, or two set side by side, is never a verdict; `puck benchmark compare` and `--against` compare counts only.
- A binary built from another tree is refused (`binaries built at X, tree at Y`, exit 86). Rebuild and rerun; never work around it.
- A pass or kernel-tree timing at a rest pose is read with presentation unbounded (`puck_world_start` `unbounded`, then `world.unbounded on`), since a paced queue idles between frames and the next frames' passes cost more, so a paced mean mixes two GPU states; the reading names its mode (`presentation:` in `world.gpu-timing`, `world.fps`), and a `!!` idle line or a mean far from its median means the window mixed states.
- Two instruments that observe one quantity and disagree are an instrument error, never a reading.

Readings are planned as one batch, not one run per question (AGENTS.md, systems that answer the same question become one). One build of a commit serves every reading taken at it. One cold bake gives every bake figure (seconds, admission, refusals, memory at peak, estimate errors, owners). The benchmark legs give frame statistics, determinism hashes, arrival ticks and pass timings together, from a warm cache. Readings owed by several lanes wait for one quiet window and run back to back. A reading is folded into another run only where that run's instrument reports it; no second timer is added to make a fold. Write the run list before the first run.

A comparison holds the document, camera, resolution, [quality settings](../../../src/Puck.World/README.md#graphics-options), backend and build configuration fixed, and reports them.

Judge a performance change by code, disassembly and load-independent counts; wall-clock and GPU timing are read beside counts, never alone, on a quiet machine ([the counting tools](../../../docs/development/contributing.md#performance-changes)). A change that puts work on a per-tick or per-frame path (delivery, disclosure, snapshot, rule evaluation, a recorder) names that path in its hand-back, and the lead reads its allocated bytes and per-tick work counts from a headless boot; one allocation reading per tick catches a whole definition re-serialized every tick. A lane's timing question is filed by the lead and run in its quiet window ([timing-requests.md](references/timing-requests.md)).

### Settling and counter scope

- `world.wait bakes` finishes CPU bake and contour work and `world.wait ready` renderer startup; neither proves GPU mesh landing. After route warmup, pause authority and `world.wait residency 20` (the deadline is required) before the measured interval.
- Pin counter endpoints to command drains at the first measured tick and lastTick+1, reading before authored commands. Arm the presentation observer only for measured ticks.
- Don't enable still-capture lighting convergence before a normal frame window: it can relight every probe each frame.
- Check a counter's scope: `FixedStaticContactWork.Process` sums every solver in the process, while rule counters belong to the boot server. `world.rate pause` pauses only the boot instance; list others with `world.instance.status` and pause each with `world.rate pause instance:<name>`. Compare deltas from `world.at` endpoints, not totals.

## A look change

A look is verified against [the visual bar](../../../docs/game/art/README.md#the-visual-bar), only on a settled scene. Read the scene from the world before judging a pixel:

1. `body.where` and the place guide (`worlds/gallery/README.md` or `<place>.md`) for what stands there and its references.
2. `world.view.pick <x> <y>` over every region: it names the placement, prototype and material. Pick does not report volumes yet, so check a region it passes through against the place guide's volume exhibits before calling it a hole (the gallery's dark volume exhibit is often misread as a black blob).
3. The authored intent: the placement's `.puck` source and the state driving it (`world.state`).
4. The view's treatment: `world.styled`, `world.exposure`, `world.lighting`.
5. Then judge the capture (`puck_capture_frame`, settled, sun held for comparisons) against the reference, heading by heading, citing the picks. `puck look <world> --attach <World>` takes every fixed camera settled in one command, as stills, a contact sheet and a five-value sheet, and prints each still's value bands and strongest hues ([reference](../../../docs/reference/cli.md#puck-looka-place-from-every-side)): read value masses and palette from those before the detail.

A change to anything temporal (the resolve, its history, jitter, reprojection, a rate or reuse decision) is also judged by a presented burst held still after settle (`puck_capture_frame` `mode: presented`, `frames` 30), compared per backend by changed pixels and the per-pixel luma range. A settled still converges its history and so hides a resolve that drops it.

The lead judges; the builder shows geometry with `puck mesh preview` and requests the captures it wants. A second judge (the `look-critic` agent or a fresh `reviewer`, given captures, picks and reference, never the builder's account) is for a milestone or a real doubt. A look change that misses the bar does not land on relative improvement alone, except under the probe rule, and then its verdict stays a fail.

## Run verbs from your own CLI copy

Build `src/Puck.Cli` in Release in your worktree, copy `src/Puck.Cli/bin/Release/net11.0/` into a fresh directory only your lane uses (`<worktree>/.claude/scratch/<lane>-cli/`), and run its `Puck.Cli.exe <verb>` from the worktree root by its literal path. Never run the `puck` on PATH: it is another build. Refresh the copy after every merge of the tip and every change the CLI reaches, since a stale copy rejects new schema members or bakes with old code. A reading in a hand-back names the commit its CLI was built from.

- A generator verb (`schema`, `registry`, `vocabulary`, `locks`, `baselines`, `branding`) without `--check` rewrites the files it owns.
- Restore a fresh worktree once (`dotnet restore Puck.slnx -nodeReuse:false`) before `--no-restore` builds or `puck references`.
- On Windows, refresh the copy only after any lease hosted by it has exited: the lease keeps its DLLs locked. PowerShell `Copy-Item <dir> -Destination <existing-dir> -Recurse` nests the directory and leaves stale DLLs; copy into a fresh destination.
- When `puck schema` reports missing XML documentation under the restricted harness, don't accept the removed descriptions: rerun with normal file access.
- A scratch repository for CLI experiments needs its own `Puck.slnx` and `git init`, or the verb joins the live lease queue.

## Boot every World with `--devices none`

A World an agent boots passes `--devices none`, or it reads the owner's pads, keyboard and mouse. Start Worlds through the `puck` server's `puck_world_start` (`checkout`: the worktree's absolute path), which builds the current sources, passes `--devices none` and `--control`, holds the GPU lease for a windowed World, and returns the `processId` for every call; `host.log` reads its stderr and `puck_world_stop` ends it ([details](../puck-world/references/running.md#an-agents-world-opens-no-physical-device)). Drive it with scripted input only; a `[gamepad]` or `[gameinput]` line in stderr means the flag was missed.

`puck_world_start` builds through the checkout's `bin` and `obj`; don't overlap another build of shared projects until it reports `started` or `refused` (CS2012). A stdin-driven windowed World names `--backend directx` or `--backend vulkan`, waits with `world.wait bakes <1-600>`, and is stopped once readings are in as [the delegate table](../delegate/SKILL.md#commands-that-pass-the-permission-checks) says.

## Build before you test

- A failed build leaves old binaries in place. Run only after a build that exited 0 after your last edit; never pass `--no-build` otherwise.
- Pass `-nodeReuse:false` to build, msbuild, restore, pack and publish, never to `dotnet test` or `dotnet run` (build first, then `--no-build`). Focus xUnit with `--filter-method`, `--filter-class` or `--filter-trait Name=Value`.
- A `git archive` tree has no `.git`; `puck test` from it builds and reuses that tree's own World.
- With `--artifacts-path`, give `puck format` the same closure (`ArtifactsPath` and `UseArtifactsOutput=true`).
- Don't edit the tree while a run reads it. Read output and exit status; exit 0 is not a verdict.
- MSBuild rebuilds by file time: a file copied back over a mutant keeps its old time. Commit the fix as WIP before injecting a fault, restore with `git restore`, rebuild, and confirm the freshly built assembly loaded.
- A Windows build meant for a Vulkan run passes `-p:PuckShaderSpirvEnabled=true`, or SPIR-V outputs are removed.

Prefer type enforcement to a test when the compiler can hold the contract: a required parameter checks every call site, where a source-scanning law misses some. When a scan law misses a real site, replace it with the type and delete the law ([writing a test](references/test-running.md#writing-a-test)). A change to the companion custody protocol is made in the model first ([the model check](references/leases-and-leaks.md#the-companion-custody-model-check)).

## What uses the GPU

GPU legs are the lead's; a lane takes `puck lease heavy` only for a heavy law its brief grants. GPU work is any windowed or offscreen `Puck.World` run and any test run that can select a device law (`[Trait("Category", "Gpu")]`, [device laws](../../../docs/development/contributing.md#device-laws)); beside another GPU job, run suites with `--filter-not-trait Category=Gpu`. `puck docs citations` boots the official world unless given `--enumeration <file>`; `puck docs links` only reads files. A World with `host.presentation: none` uses no GPU.

- One GPU job per GPU at a time; CPU work runs beside it.
- Ask the machine with `puck host load` (`GPU busy (Puck.World 4242)` or `GPU idle`). A process search of your own matches its own command line, and a headless World holds no lease; let the lease decide.
- Stop only processes you started, by the PIDs you recorded. Let `puck lease` own recovery.

### Leases and admission

The [lease reference](../../../docs/reference/cli.md#puck-leaseshared-machine-work) owns how leases queue and admit:

- Every World the CLI starts is admitted by one launch path; add no lease around it.
- Heavy `puck` verbs (`gate`, `affected`, multi-world `test`, `mesh audit`, `mesh preview`, `mesh scene`, `official engine`, `official build` without `--engine`) admit themselves, wait boundedly and refuse with exit 2; never wrap them in `puck lease heavy`.
- `puck lease heavy --holder <leg> --wait 7200 -- <command...>` is for a command that is not a `puck` verb (a hand build, a CPU-heavy suite), once per run; `--exclusive` for a timing leg. A focused GPU law takes `puck lease gpu`.
- Without `--wait` a held lease refuses at once; read the exit code and first lines.
- Timing is the lead's, under `puck lease quiet` or a World started for measurement.

The full procedure is in [leases and leaks](references/leases-and-leaks.md#leases-and-admission).

## Flake or failure

Re-run a failed leg once, alone, with nothing else on the GPU and no heavy build beside it.

- **Flake:** the first failure was a timeout, a bind or readiness wait, or a teardown error, and the leg passes alone. Report it as a flake with the original message.
- **Failure:** it fails again, or the first failure was a wrong value (a pixel verdict, a state hash, a work count, a refusal reason, an assertion, a validation message). Never re-run a wrong value hoping for green. Decide from the code whether the code or the check is wrong (AGENTS.md, "The code outranks its tests").

Before stopping a hung process, capture its managed stacks with `dotnet-stack report -p <pid>` where installed (installing it is owner-only [machine setup](../../../docs/development/contributing.md#setting-up-a-machine)).

## Checking for a leak

A leak is memory that climbs across repetitions of one action, read after a full collection (`host.memory collect`), never from a long session's working set. Drive one World from a stdin script, warm up, repeat the cycle 10 to 20 times and compare the floor ([the method](references/leases-and-leaks.md#checking-for-a-leak)).

## Branches

`git log A..B` says nothing about ancestry. Check a base with `git merge-base --is-ancestor <base> <head>` and its exit status, and count how far behind with `git rev-list --count <base>..<integration tip>`.

## Route adjacent work

| Skill | For |
|---|---|
| [`orchestration`](../orchestration/SKILL.md) | Coordinating lanes, landings and machines. |
| [`review-passes`](../review-passes/SKILL.md) | Review passes and verifying a review-and-fix pass. |
| [`maths-laws`](../maths-laws/SKILL.md) | The Maths law suite. |
| [`gaming-bricks`](../gaming-bricks/SKILL.md) | The emulator suites. |
| [`rendering`](../rendering/SKILL.md) | Captures, parity and GPU counters. |
| [`puck-world`](../puck-world/SKILL.md) | Running `Puck.World`, stdin scripts, replays and test worlds. |
| [`tooling`](../tooling/SKILL.md) | Host admission, leases and the CLI's build. |
