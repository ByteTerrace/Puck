# Scheduling machines

The lead's procedure for the GPU, the machine's commit and quiet time.
[The skill](../SKILL.md) routes here.

The GPU, the machine's commit and quiet time are one shared resource, and the lead schedules the
whole rather than letting each lane take it (the owner's direction): otherwise the same expensive
boots, bakes and timings run once per lane and collide.

- **One GPU leg per GPU at a time.** A second GPU leg waits or goes to another GPU. CPU work, builds
  included, runs beside it: a correctness leg's verdict does not depend on load, and a leg that times
  out under load is re-run once alone and reported as a flake
  ([verification](../../verification/SKILL.md#flake-or-failure)). Booting a windowed `Puck.World` is a
  GPU leg even when only its startup is measured; a headless one is not. A wrong value under load is
  a failure whatever ran beside it, and deliberate CPU contention (a burner for a flake proof) is CPU
  work like any other. When a burner lane's neighbours have legs that time out, those legs are
  re-run once alone and reported as flakes, never as failures; only a wrong value counts against the
  change under test.
- **Allocate by fixed capability** (CPU class, GPU, RAM, OS, network), mapped once and checked every
  turn. Free-memory and free-disk snapshots fluctuate and do not define a machine's capability.
- **Read lease pressure** with `puck lease list` (each of build, gpu and heavy with its holder, lane
  and hold time, then its queue in admission order) before starting a GPU or heavy leg and while
  draining for a window, and `puck lanes` for the same queues per lane. The lease's holder is the one
  record of who owns the GPU; a GPU that looks idle is not a grant.
- **The lead's GPU legs are batched and short.** One warm boot on the integration head checks several
  lanes' verification requests. `puck lease gpu` shares its slots between windowed Worlds while host
  admission covers each one's measured need and video memory is not full; a timing leg takes the
  lease `--exclusive`. A windowed leg is a boot, the place a request names, a presented burst while
  moving and the counters, then the World stops; two backends are two short runs. A windowed World
  holds a large share of memory within a minute of boot (`host.memory` reads it), so tune on a
  headless World. The lead's verification window outranks lane legs, and a red result goes back to
  the lane that owns it. A check that needs the owner present (their hardware, their eyes on a
  window) goes ahead of the GPU queue for a minute or two, and any timing it overlapped is
  discounted.
- **The benchmark runs once per batch** on the merged tip, never once per lane
  ([what the lead runs](../../../../docs/plans/benchmark.md#what-the-lead-runs)). The standing set
  (`puck benchmark` with no `--world` or `--route`) plays the debug world, so it waits while the
  debug world is not validated. The gallery root has no `routes` row yet, so the batch plays a lab's
  own route, such as `puck lease quiet --wait 600 -- puck benchmark --world
  worlds/debug/labs/tree.puck --route tree-walk` (the tunnel lab's `tunnel-walk` and the climbing
  lab's `climb-wall` are the others). Its report is the reading for what it ran and no more: every
  frame-bar verdict names the device, size, topology and route, and the legs it lists unrun with
  their reasons. A landing never waits for it.
- **Fix the scheduler before working around it.** An admission, lease or harness defect that stalls
  work is a top fix, briefed the day it is found, never a wait every lane absorbs.
- **Measure the process as the engine is measured.** At each window, record in the window's commit
  message each lane's wall time, its time blocked on a lease or admission, and the time from its
  hand-back to its landing. A change to this process is an experiment with a success line set in
  advance (lanes landed per day, hand-back to landing, lane-hours lost to waiting), kept only if it
  wins.

**Settle windows** clear the machine for timing, scheduled by state, not the clock. Timings are owed,
not skipped: while lanes keep the machine busy every wall-clock reading is indicative, and the lead
keeps a list of the quiet-window readings owed. When to weave a window in is the lead's call alone,
never an owner question (the owner's ruling).

- **Trigger:** a wave of related lanes has landed, a decision waits on a measurement, or a few hours
  have passed. Never wait for the machine to go quiet on its own.
- **Size it to the decision.** A binary bar (a cold bake against its forcing figure) needs one or two
  samples of the candidate, not A/B pairs; a per-pass GPU question is a same-World lever toggle read
  from `world.gpu-timing` at a few stops, which needs only the GPU lease; the full quiet A/B window is
  for frame-time or CPU timing claims where noise could flip the verdict. A window that would idle the
  lanes for hours to sharpen a decision already clear is cut. Bounded `--window-seconds` slices keep
  one window from starving others; they are not a way to overlap lanes.
- **Drain:** launch no new lanes and let running ones reach a stopping point; their builds queue.
- **Hold:** `puck lease quiet --holder lead -- <recipe>` takes the build, GPU and heavy leases
  together and waits for `puck host load` to report idle.
- **Measure:** one fixed recipe so windows compare. While the debug world is not validated, that is
  a lab route's benchmark, windowed boots of a gallery root on both backends, and a gallery root's
  cold bake per backend, plus the measurement of the moment.
- **Record and release:** the numbers go in the commit message of the change the window measured; the
  owning plan says only whether its bar is met and what comes next, with no reading, date or SHA.
  Then the leases return. A reading the window could not take is the lead's to retry or route. A
  display found off is the one interruption: the lead sends the owner a push notification at once
  (the owner's ruling).
- **Sweep the corpus:** a wave's closing window also sweeps the documentation
  ([keep documents from rotting](../../../../docs/development/documentation.md#keep-documents-from-rotting)).
  1. Run `puck docs links` over every hand-written page.
  2. Split the corpus into areas, one reader each, and give the least reliable reader's area a second
     full reader.
  3. Each reader sorts every page and large section into keep, shrink (with a target size), merge or
     delete before writing fix findings.
  4. Every finding is checked against the code by the lead, or by a second reader of another family
     where one pays and the foundation's no-standing-review ruling allows it.
  5. One lane applies the result; the lead reviews its diff.

  The report states each area's reader count, because consensus on findings is not coverage of pages.

**The load governor.** On any machine that hosts many agents, `puck host load` samples the machine's
load and names its state; under a watcher, `puck host load --watch` prints one line per transition
(`CAPACITY`, `LOADED`, `PRESSURE`, `GPU busy`, `GPU idle`):

- On capacity, admit the next job. Heavy and GPU jobs share the machine by measured headroom
  ([verification](../../verification/SKILL.md#what-uses-the-gpu)); `puck gate` and `puck affected`
  acquire a heavy slot around each heavy suite, and a run that must not share the machine passes
  `--exclusive`.
- On pressure, admit nothing: admission waits rather than letting a running agent be killed. The
  thresholds scale with the machine and the code is their source of truth (`HostLoadThresholds.For`,
  [CLI reference](../../../../docs/reference/cli.md#puck-host-loadadmission-lines-for-the-machine)).
- On GPU idle, start the next GPU leg. A device test host counts as GPU work.
- Lease admission rotates between lanes: the lease goes to the oldest ticket of the lane that held it
  least recently. A lane is the first word of `--holder` (or `--lane`), so start every holder with
  its lane's name (`--holder "bars-and-pick timing"`); `puck_world_start` takes the same `holder` and
  `lane`. A killed waiter leaves a ticket the next waiter drops
  ([CLI reference](../../../../docs/reference/cli.md#puck-leaseshared-machine-work)). CLI copies of
  different ages can disagree on the scheduling policy and leave a resource unclaimed: stop the old
  queued caller (`puck lease gpu --help` states the policy).

**Processes.** An agent stops only the processes it started, by the PIDs it recorded at launch, never
by a command-line pattern: a filter on a common string matches other lanes' builds and tests, which
then fail with verdicts that are not evidence, and must re-run their failed legs alone. A brief that
starts background work says to record each PID and stop only those. The lead may stop a hung process
that belongs to one of this repository's worktrees (the owner's ruling): when `puck lease list` shows
waiters stuck on "waiting for host capacity" with the lease idle and `puck host load` names an idle
`start … ready=False` row, the lead stops it, tells the owning lane, and treats the hang as that
lane's finding.

Every `dotnet build`, `msbuild`, restore, pack and publish passes `-nodeReuse:false`, in every
family's brief, because a reused MSBuild node outlives the build and holds memory. `dotnet test`
never takes it ([verification](../../verification/SKILL.md#build-before-you-test)).
