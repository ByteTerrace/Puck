# The job system

One scheduler for frame-critical work, the deterministic parallel tick, background bake and GI, and bounded waits (`PresentationRate`, `JobPool`, `WorldStepThread`, `HostWaits`). Remaining job-system work is tracked in [the bake and residency plan](../plans/bake-and-residency.md).

## What the job system holds

- **Response selection.** A change of held response arms preserves the manifest because it registers every arm. The delivered document applies those same indices to its bound projection. Analytic contact replaces the changed rows in their existing ordinal ranges, reposes space-local shapes and updates the affected grid buckets. A published navigation field retains its old geometry. A change of layout or of a projected surface dependency takes the full compilation path.
- **First portal view.** A camera follow registers that camera's operands and clock bindings. It leaves pending state deliveries available for the first scene follow. A palette edit compares the shared authored structure before consulting canonical digests. Each in-flight relight stage keeps input storage for its largest observed batch.
- **Door swaps.** A door swap under the analytic contact set re-probes only the rigid bodies the changed rows' colliders can reach (`WorldPopulation.InstallResponseSolids`), with a solid or line-of-sight field beside the set and with a change the sleepers already owed settled first; a world with contact spaces whose placement moves, or a field contact provider, still wakes every body. A rigid body's surface slots name a static collider by its row and its ordinal among that row's colliders (`IContactField.SurfaceIdentity`, `WorldColliderSet`), so a swap that changes the door row's colliders leaves every other row's warm start standing. Per-session state delivery on a door swap follows only the changed rows (`WorldSessionSink.DeliverState`, `WorldDeliveryCursor.FrameMoved`): the frame check reads the rows the store names as moved since the audience's frame was proven; a run of holdings moves and value installs, however many since the audience was last asked and in any order, is adopted into the audience's definition row by row (`WorldDisclosureImages.TryReadSourceRun`, `AdoptHoldings`); the placements section is digested over a tree of its rows' digests that a holdings move takes over (`PlacementRoot`), folding only the swapped rows' paths; the scene identity takes the frame's new digest and re-reads only the moved rows; and the placement delivery compares only the ordinals the swaps replaced (`TryAdvancePlacements`).
- **Bounded waits.** Fence, device, present and image-acquire waits pass the door (`HostWaits.OnDevice`, `PaceOn` over `IWaitSlices`, `GpuTeardown`, Vulkan's acquire as slices), and the live requests and the synchronous seams over asynchronous work settle through it (`HostWaits.Settle`, `SettleResult`). Dedicated threads (GPU fence watchers, audio, capture and camera threads, pollers) idle as consumers (`HostWaits.Idle` over a handle, an event, slices or a period, `IdleAny`), so a watchdog slice that passes records no expiry. A lost device's rebuild resumes across iterations: while the adapter is absent the host polls it after each control phase (`DeviceLossRecovery.Poll`), backing off within the iteration's allowance and rendering nothing, so the console and the control phase run on until the device returns or `ReacquireBudget` ends the run. `WAIT001` holds every project under `src` but the analyzer and the generators: a runtime project to every blocking member, and a tool (the `puck` verb assemblies and the Post batteries, `PuckWaitRule=tool`) to its native waits alone. Its proofs read a completion tested on the path, an earlier exit unless complete, and a continuation's antecedent. Beside the door, the bindings and the lock-file polls (`FileLockWait.Acquire`, `ConfinedDirectory.AcquireLock`, `FileLock.Acquire`), four sites that cannot see the door are exempt, each with its reason: `Puck.Confinement`'s two install lease waits and the linked `build/` sources' git reads and delete retry. Calibrated wait budgets sit well above observed runs: `DirectXSurfaceCompositor.FrameLatencyWaitBudget` (100 ms), `VulkanFramePresenter.PresentWaitBudget` (50 ms), `GpuTeardown.Deadline` (10 s), and `DeviceLossRecovery.ReacquireBudget` (30 s). Three defaults have no exposing distribution because observed runs have not exercised them: `VulkanFramePresenter.ReplacementWait` (100 ms, acquire and fence), `HostWaits.SlicedWakeLatency` (1 ms, Vulkan present-wait slices), and `DeviceLossRecovery.ReacquireBackoff` (250 ms, first-attempt recovery).
- **The pool.** `JobPool` (`Puck.Hosting.Jobs`, `max(2, ProcessorCount - 3)` workers) has strict class order (`Frame` > `Tick` > `Bake` > `Lighting`) with a weighted fair share among each class's owners by urgency (`JobUrgency`), resumable bounded background units (2 ms), run-after dependency edges, pump-owned pollable fork operations, the hysteresis background cap while the frame thread works, per-consumer bounded `System.Threading.Channels` result channels, admission from the byte account and clean shutdown settlement, with the host loop wired to it ([the concurrency design](#the-concurrency-design)). The mesh bake runs on it ([the bake on the pool](#the-bake-on-the-pool)), and so do `BackgroundBuild` and every build through it, the pass-pipeline cache's creations, `GpuImageLeases`' disposals, `ShaderCompiler`'s compiles (`ShaderCompileTurns` is gone), `SdfKernelTreeLoad`, `WorldServer.Reflow`'s preview, `NavigationRuntime`'s bakes and goal fields through `IBackgroundJobs`, and `ManagedFontAtlasGenerator`'s raster fork ([the host and runtime on the pool](#the-host-and-runtime-on-the-pool)), the presentation's CPU work ([the presentation on the pool](#the-presentation-on-the-pool)), `WorldDiagnostics`' witness reads (a `Lighting` fork through `PoolFork.For`) and `WorldPackageDocuments`' loads (a `Bake` job). The scheduler analyzer holds it ([the analyzers](#the-analyzers)): SCHED001 refuses CPU work started or sized beside the pool in every runtime project, LOCK001 a lock held across a wait reached at any depth of calls unless the lock is marked held across waits by design, and LOCK002 two locks taken in both orders.
- **Crossing scan partitions.** The boundary scan's selection, seam sweep and portal observation run in fixed partitions of 32 seats (`WorldBoundaryScan`): a partition records its latch changes (`WorldPortalOccupancy.Changes`) and its arrival-border releases as views over state it only reads, and the join makes them face by face, seat by seat, the serial scan's order; the portal gates, the crossing narration, the winners and the transfers stay serial.
- **Rigid advance partitions.** The rigid step's probes (with each body's surface manifold) and its commits (with each body's finish) run in fixed partitions of 32 entity indices with partition-owned scratch, and the `FixedRigidWorld` solve runs island by island (`FixedRigidIslands`: the bodies a chain of manifolds through dynamic bodies joins, numbered by lowest roster body, each island's manifolds in the one sweep's order filtered), the islands forked as `Tick` jobs (`WorldPopulation.RigidPartitions.cs`). Serial still: `PrepareRigidStep` (its action state writes the arena's register lanes), the body pairs' manifolds (they write the shared partner index), the solve's opening and close, and the contact store. A pile is one island, so one tall stack still solves on one thread.
- **Silo and multi-world rows.** A master step's rows fork as `Tick` jobs on the silo's job pool (`--workers`) after the serial transfer drain, each reading its neighbours as of the previous collect, and the tick thread settles the wave in name order (`WorldSiloHost`, `WorldInstanceHost.StepInstances`). An armed cadence captures at most one row a master step, encoded off the step (`WorldSiloHost.CaptureRowsArmedByCadence`, `TryCaptureRow`). Every path into a row from outside its step crosses the row mailbox, but for the published intent batch, a prototype or content fetch and an extension runtime's operations, which take the gate on their own threads by design: a colocated intent, routed submission and route question each cross the destination row's mailbox (`WorldLocalForwardedAuthority`, `WorldServer.TryPostToTickThread`) and are resolved at its next tick boundary, where a submission's completion and a route question's task are answered (or at the boundary the destination's onward route leads to); a destination that froze for retirement with the request posted answers it with a refusal, and a traversal carries its hop count across each mailbox.
- **Serial tick and produce cuts.** A body keeps its support answer across steps while its field's support stamp (`IContactField.TrySupportStamp`) and the contact-field version stand (`BodySupportMemo`); `SdfBoundsCache` answers a clearance reading (`IFieldBounds.TryClearanceBounds`) from a clear enclosing box over an isotonic program; a hand-written shape's gradient is its dual (`SdfFieldEvaluator.EscapeDuals.cs`: convex polygon, path, glyph, sampled region; the star and regular polygon are a formula with a generated dual), so no shape reads the tetrahedral stencil. Draw-record uploads were already change-only (the row journal, each record's word diff, `GpuRegion.WriteRuns`). Fact derivation compares only the slots written since its last read, every slot on its first read, after a wholesale reset and when the contact field moved, with a rotating sample beside them under checked notes (`WorldPopulation.CollectFactCandidateSlots`).
- **GI as Lighting jobs.** The irradiance volume's CPU work runs on the pool as jobs of one `Lighting` owner in the volume's order (`SdfMeshIrradiance.Jobs.cs`): its scene build, its words' preparation, a diagnostic's scene, its windows' refill, its probe caches' upkeep, its probe scene upload's cut, and its trace run, the coordinator of its traces and relights. The trace run (`SdfMeshIrradiance.Trace.cs`, its batches in `SdfMeshIrradiance.TraceBatch.cs`, its placement's rounds in `SdfMeshIrradiance.Placement.cs`) is an explicit resumable state machine: every point where it blocked on a device answer (a batch's selection, a placement's first trace and each round of trials, a relight, a publish step) or on the caches' upkeep is a stage it parks at, holding no thread, behind the probe service's non-blocking `SdfMeshProbeGpuWork.TryFinish`; the answer's completion, on the pump or the service's teardown, wakes it (`SdfMeshIrradiance.WakeTrace`), which submits its next unit, and its listing and a batch's relights stop at the unit's bound and resume at the next cell or run. Results settle into one channel a staging drains as it begins and at `Publish`, and the parallel parts fork on the pool through an explicit target (`ForkTarget`, `PoolFork`'s overloads that name a pool and a `JobClass`). A lighting-converged frame waits on none of it: it builds its own scene, prepares its own words and refills its own windows on its own thread, and takes the trace run over where no worker holds it (a parked run, or a queued job, which it cancels) to drive the background run's yield and its own drain at `Frame`, within its convergence deadline and its pump allowance, handing what is left back to the pool; a run a worker holds leaves the frame answering waiting. The volume's disposal ends the run at once, mid-wait included, handing the answers its parts still write into to the probe service, which frees them as it is disposed; the pool's settlement cancels a queued unit and finds no job for a parked run. A listing's ordering, a drain pass's resort and a batch's acceptance each run as one stage.
- **Native state storage.** The arena's scratch leases natively; the journal is a native numeric record beside a managed root log in write order, which commit and rewind truncate at the same marks, so a rewind restores an overwritten text cell's exact reference; numeric columns are native, and a relayout adopts the rebuilt arena's column storage whole; and the tick's deliveries lend native register files and keep native copies.
- **Replay-burst hook barrier.** A fast-forward burst steps at most `min(FastForwardBurst, nextBarrier - completedTick)` ticks (`WorldReplayTape.FastForwardBurstBefore`), the barrier the earliest tick any hook must fire on: armed `world.wait` releases, `world.at` lines and schedule steps, capture rows and a test run's export, combined for the boot world by `WorldHostStep.NextBarrier` and asked of a silo row through `WorldInstance.NextBarrier`, once before the burst's first tick by `WorldServerStepShell.TryStep` and the instance waves.

## The scheduler

`JobPool` (`Puck.Hosting.Jobs`) is the one pool:
`JobWorkers.Count - 1` threads, and at least one, in `JobPool.WorkerClass`,
behind the frame thread. It runs foreground forks by `JobClass` (`Frame`, then
`Tick`) with partition indices from each fork's own counter, one completion and
error policy (every partition runs, then the lowest-numbered failing
partition's exception is rethrown) and wake signals topped up rather than added
(`PendingWakes`), and background jobs (`Bake`, then `Lighting`) under the rules
below. The mesh bake, the irradiance volume's CPU work and the presentation's CPU
work run on it, and so do the host's and the runtime's builds, compiles,
disposals, previews and navigation bakes
([the host and runtime on the pool](#the-host-and-runtime-on-the-pool)).

**One pool, sized from the machine.** `max(2, Environment.ProcessorCount - 3)`
workers (`JobWorkers.MachineWorkers`): every logical processor less the frame
thread, the simulation step's thread and the audio render thread; the Steam
Deck runs 5. Nothing else in the engine starts a CPU worker, which SCHED001
holds ([the analyzers](#the-analyzers)), so these move
onto it: the thread-pool `Task.Run` sites below, and every site that sized work
from `Environment.ProcessorCount` on its own (`GpuPassPipelineCache`'s
`BuildConcurrency` and `ShaderCompileTurns` are gone, their turns now the
pool's workers, and `ManagedFontAtlasGenerator` forks through `PoolFork`). A
process whose host composed no pool (a tool, a law) runs on one offline pool,
`JobPool.Offline`, made at first use. Code below the host forks through
`PoolFork`, which reaches the pool as `IForkPool`, and submits resumable
background work through `IBackgroundJobs`: each worker names its pool as it
starts (`PoolFork.WorkFor`), so a fork opened inside a unit or a partition runs
on that pool at that work's class, a thread that names its pool and class
itself (a lighting-converged frame's own GI work) forks through `ForkTarget`,
and any other thread no pool runs forks across the runtime's pool. A worker never
waits for the byte account's room. Threads are to run at normal OS priority;
what protects the frame is the class order, the bounded unit, the dependency
rules and the cap. Workers run at `HostThreadClass.Forked` as the standing priority default, matching the step thread's lane.

**Classes, in strict order**, each shared within among its owners by their
urgency and ranked within an owner by its comparer (ties by submission order;
[the concurrency design](#the-concurrency-design)): `Frame` (view recording, the residencies' packing and
upload recording, the pose pack, a lockstep frame's converging irradiance
drain, the frame's offloads: the demand measure and the host's pack ahead),
`Tick` (the parallel tick's partitions), `Bake` (the mesh bake's group
stages and lattice answers ranked live by `SdfMeshPathBake.RankOf`, kernel-tree
compiles, shader pipeline builds, the composition build, the presentation
query field, the mesh region's packs, the look compositions, the minimap's
ground, the far products) and `Lighting` (the irradiance volume's CPU work in
its own order, response preparation, the reflow preview). The scheduler takes the
policies as comparers and decides no priority of its own. A join on the frame
thread takes the control plane's wait budget; a fork unfinished by then is an
operation the frame thread polls after the next control phase, keeping its
storage and its inputs' versions.

**The bounded unit is the preemption.** A background job is a sequence of
resumable units, each bounded in work (2 ms), and a worker checks for
higher-class work between units, so a `Frame` or `Tick` fork waits at most one
unit for every worker. Each owner counts the units that run past the bound and
its longest (`JobOwner.UnitsOverBound`, `LongestUnit`).

**Dependencies: a wait is not a unit.** Nested parallel work is a fork the
parent helps with, inheriting its class. Job-to-job dependencies are run-after
edges, and queues hold only runnable work; a wait on I/O stays asynchronous
outside the pool and enqueues the job when it completes, and a wait on the
device is a park the device's answer ends (the irradiance volume's trace run). A
`Frame` job never waits on a background job: it reads the latest published
result, and a lockstep frame takes its GI's own work over where no worker holds
it and runs it at `Frame` on its own thread. A publisher whose result channel
is full parks, holding no worker.

**The cap that protects the frame.** While the frame thread works (from the
control phase to the end of produce) background classes run on at most
`cap - foregroundWidth` workers. The cap drops by one at once after an
iteration over budget and rises by one only after 60 consecutive iterations at
least 1 ms under it, tick and non-tick iterations keeping separate records;
the budget and work time are `HostFrameTimeline`'s with the paced wait
excluded. During the pacer wait every worker is open to background, and no unit
starts within one unit bound of the pacer's deadline. A background job admits
its workspace and result storage from the one byte-accounting owner before it
runs, keeping the dependency-progress contract (the first deferred job holds
its place; a job with nothing else of its owner admitted is admitted).

**The one handoff into the frame thread.** One primitive, a bounded
`System.Threading.Channels` channel with the frame thread as its single reader,
drained with `TryRead`, one channel per consumer and result kind, drained at
the owner's own latest install point (`BackgroundBuild.TryTake`,
`SdfCompositionFrameSource.AdoptBuild`, `SdfGpuWork.Pump`,
`SdfMeshIrradiance.Publish`), so a result ready before the poll installs on the
same frame it does today. Simulation never reads a channel. A channel's
capacity is the most results its producer can land in one frame, its bytes a
reservation from the memory owner. A faulted job delivers its exception
through the channel; a cancelled result goes to the owner's discard action; at
shutdown the host cancels every job, runs the pool to quiescence, drains every
channel take-or-discard on the frame thread, and only then disposes the render
root and the device. Moved onto it: `SdfKernelTreeLoad`, the composition
build, the irradiance volume and `SdfMeshProbeGpuWork.Scene`'s export, the
bake's pool, `BackgroundBuild.Start`, `GpuImageLeases`' disposer,
`WorldFramePresenter`'s rebuild and responses, `WorldServer.Reflow`,
`ShaderCompiler` and its turnstile, and `NavigationRuntime`'s domain bake. Not
moved, and marked `[OffPool]` with its reason wherever SCHED001 holds the
project: I/O, which completes into its
owner's channel; verb-driven tools (the capture encoder, diagnostics); and
dedicated threads (audio render, input
loops, sockets, the hot-reload agent, the code warmer, the machine worker,
whose `QueuedWorkerLifecycle.Drain` should reuse one retained reset event
rather than allocate one per synchronous step).

**The scheduling stage is the first policy.** The frame plan
(`PresentationRate.Holds`, `SdfUpdateRateTiers.HeldHertz`,
`PresentationPhases`) says whether an iteration carries a tick, which rated
tier is due and which bodies pose; the `Frame` forks take their work from it,
and the scheduler re-decides no rate. Rated items' phases are not balanced across frames (`PresentationPhases`), so a long frame can land two items half a period apart on one frame; a held body's motion no pack has posed yet lies outside its `MotionReach` bound, and rate-held views show a held body's pose for the single frame they lag a camera cut.

### The concurrency design

What the pool does, for cross-family review and for the migration to code
against.

- **Owners and jobs.** `JobPool.CreateOwner` makes a `JobOwner` for one
  subsystem: its class, its urgency (`JobUrgency`) and its comparer. Only `Bake` and `Lighting` take
  owners, so nothing queued is foreground work and no frame or tick fork can
  wait on a queue. A job is a `BackgroundJob` whose `RunUnit` does about
  `JobPool.UnitBound` of work and answers `JobStep.Continue` (queued again at
  its rank) or `JobStep.Done`; `JobUnit.Spent` says when the bound has passed,
  `JobUnit.Budget` hands the bound to code below the host as a `WorkBudget`
  (`Puck.Abstractions.Jobs`), which resumable work (`IResumableWork`) reads at
  its resume points, and `JobUnit.Fork` opens nested work at the job's class.
  `JobPool.Submit` queues a job under its owner with its channel, its run-after
  predecessors and its `JobAdmission`. Within an owner a worker takes the job its
  comparer ranks first, ties by submission order. Owners that share a `JobPeers`
  (several instances of one subsystem, one residency's bake beside another's)
  offer only the first of their best jobs by the peers' order, and compete with
  the class's other owners as one, at the peers' urgency; a peers' order that
  reads inconsistently for a moment names no first, and the class then takes
  without it. Comparers and peers' orders are read live, under the scheduler's
  gate; `JobOwner.Rerank` reorders an owner's queue once its inputs move.
  Disposing an owner cancels its jobs and retires it.
- **Within a class: weighted fair share by urgency.** Each competitor (an owner,
  or one set of peers on one pool) keeps an account of the class's time in the
  class's virtual time (`JobShare`): a unit costs its ticks times the
  competitor's stride, one for `JobUrgency.Awaited` and `JobPool.AwaitedShare`
  for `JobUrgency.Backlog`. A worker takes the competitor whose account is
  least, ties by its next job's submission, charging one unit bound as it takes
  and settling the unit's own length as it returns (a refused admission or a
  cancelled take gives the turn back). The class keeps a clock, the account of
  the competitor taken last, which only rises: a competitor whose work comes
  back after none was runnable stands at the clock, so the next worker the cap
  frees takes it ahead of every competitor that ran meanwhile, however long
  their queues; and no account stands more than `JobPool.ShareLeadUnits`
  backlog units past the clock, so one long unit (a compile, a driver's
  pipeline creation) puts its owner's next job behind a bounded run of others'
  units. While several have runnable work, an awaited owner is given
  `AwaitedShare` times a backlog owner's time, and a backlog owner never less
  than its share. Awaited: the shared owners (builds, compiles, disposals,
  previews, navigation bakes, kernel-tree loads, the source watch), the
  composition's build, the mesh region's packs, mesh restores and every
  presentation kind (`WorldClientJobs`: the query field, looks, the minimap's
  ground, far products, response preparation). Backlog: the bakes' peers and
  their floor judgements, and the irradiance volume's work. So a composition
  rebuild, a query field, the minimap's ground or response preparation waits
  for one unit per worker at most behind a cold bake or a trace run, whatever
  they have queued.
- **Gates.** One `System.Threading.Lock` guards the background scheduler: each
  owner's two heaps (runnable jobs that hold or need no admission, and those
  still to admit), its deferred job, its waiting and running sets, the
  competitors' accounts, the classes' clocks and the edges. Units, admission requests, reservation releases and discard actions
  run outside it, and a comparer under it calls nothing. The foreground fork
  path takes no lock: slots and counters move by interlocked operations as
  before.
- **Workers.** A worker takes foreground partitions first, then background
  work within a permit: a background fork's partitions before another job's
  unit, `Bake` before `Lighting`. It looks at the foreground after every
  partition and every unit, and a worker joining a fork of its own, or running
  one inline, runs the untaken partitions of every class above it between its
  own (a `Tick` join the `Frame`'s, a `Lighting` join the `Bake`'s and the
  foreground's), never another job's unit, so a fork waits at most one
  partition or unit for any worker. A fork opened inside work the pool runs, a
  partition or a unit, runs at that work's class whatever it names. A serial
  pool keeps one worker, which runs background work alone.
- **Edges.** A job with unsettled predecessors waits outside every queue; the
  predecessor that settles last queues it. An edge orders and carries nothing:
  a faulted or cancelled predecessor releases its successors as a completed one
  does. An edge points only at a job already submitted, so the graph has no
  cycle.
- **Admission.** A job's `JobAdmission` (a `MemoryAccount.Owner` and a peak) is
  asked for once, outside the gate, when the job is next to run, through
  `MemoryAccount.Owner.TryReserve`, one request at a time per owner. A refused
  job is deferred and holds its place: no later job of its owner that needs an
  admission is asked for before it. It is asked again once
  `MemoryAccount.RoomEpoch` moves (one idle worker polls every
  `MemoryAccount.RoomSlice`, since the account wakes no worker), or once nothing
  else of its owner is admitted, when it is admitted whatever the room says and
  counted as an alone admission (`MemoryAdmissionReading.Alone`). Its promise
  is released as it settles unless `JobAdmission.KeepsReservation`; what its
  result still holds stays charged to its owner. A channel holds the jobs
  themselves, so the result storage the admission covered is the channel's
  bytes, and the channel reserves nothing of its own.
- **The cap.** `HostLoop` drives it: `JobPool.BeginFrameWork` at the control
  phase, with whether the iteration is expected to carry a tick;
  `JobPool.EndFrameWork` at the end of produce; `JobPool.BeginPacerWait` with
  the pacer's deadline, which the presentation adapters open through
  `HostLoop.OpenPacerWait` before each wait; and `JobPool.RecordIteration` as
  each iteration closes, with its work (the paced wait excluded) and the period
  it was paced to, both `HostFrameTimeline`'s: `OpenPacerWait` notes the
  iteration's period on the timeline (`HostFrameTimeline.NotePacedPeriod`), the
  one door every paced iteration passes, headless or windowed, and `host.frames`
  judges intervals against the same period. While the frame works a permit is
  granted while fewer workers hold one than the cap less the workers running
  foreground partitions. During the pacer's wait every worker may hold one
  until one unit bound before the deadline, and none after it until the next
  frame's work begins. Tick and non-tick iterations each keep a cap, from every
  worker down to `JobPool.LeastCap`: an iteration over budget drops its kind's
  by one at once, and `JobPool.CapRiseIterations` in a row at least
  `JobPool.CapRiseMarginMilliseconds` under it raise it by one. A unit already
  running when the cap falls finishes; the cap applies from the next.
- **Channels.** `JobPool.CreateChannel` makes a `JobChannel` (a bounded
  `System.Threading.Channels` channel whose one reader is fixed by its first
  read) with a discard action. A completed or faulted job is written to its
  channel, the fault in `JobResult.Fault`; a cancelled one goes to the discard
  action on the thread that settles it. While a channel holds its capacity
  the pool starts none of its jobs that have not run (`JobOwner.CandidateLocked`),
  and the read that makes room wakes a worker, so a channel no one reads holds
  its capacity and the results of the jobs running as it filled. A job settling
  into a full channel parks with it and enters as `JobChannel.TryRead` makes room, in the order
  its handoff reached the channel: the handoff is made outside the pool's
  gate, so two jobs settling on two workers may arrive in either order, and a
  consumer that needs an order reads it from the jobs. A job may be submitted
  again once its consumer has taken it. A consumer
  whose install point runs on one thread at a time but not always the same one
  (a residency's preparation, on the frame thread or on its pack lane) hands
  the reading on as each drain ends (`JobChannel.ReleaseReader`).
- **Settlement.** `JobPool.Settle` cancels every job, settles at once the ones
  no worker holds, tells each one a worker holds that it is cancelled
  (`BackgroundJob.OnCancelRequested`, outside the gate) so a unit running a
  call it cannot split stops the call, opens every worker to the units still
  running and waits for them, then hands what every channel holds to its
  discard action on the calling thread; a job submitted afterwards is
  cancelled at once.
  `HostLoop.SettleJobs` runs it on the frame thread in each presentation
  adapter's teardown, after owed frames settle and before the device drains and
  the render root is disposed, and as a headless loop ends. `JobPool.Dispose`
  settles what is left, lets the workers take every fork partition still
  untaken, and joins them, reporting each synchronous budget it waits past.

Standing pool defaults: `JobPool.UnitBoundMilliseconds` (2 ms), `JobPool.UnitGraceMilliseconds` (0.5 ms—a unit returns at its first resume point past the bound), `JobPool.LeastCap` (1), and the frame-cap hysteresis defaults `JobPool.CapRiseIterations` (60) and `JobPool.CapRiseMarginMilliseconds` (1 ms), retained as defaults because no measured workload exposes repeated cap oscillation. Fair-share weights are calibrated at `JobPool.AwaitedShare` (4) and `JobPool.ShareLeadUnits` (8), landing near bake groups roughly two minutes earlier on a cold bake for about 10% total bake overhead. `JobOwner.UnitsOverBound` and `JobOwner.LongestUnit` count each owner's overruns, and `JobPool.ReadScheduler` reads the cap, permits, and queues.

### The bake on the pool

`SdfMeshPathBake` runs on the pool its library names (`SdfMeshLibrary.Jobs`,
the composed pool in a World; a lazily made offline pool for a tool's or a
law's bake) under one `Bake` owner per bake, ranked by `JobOrder`: readbacks,
then answers and other urgent work in arrival order, then stages by
`SdfMeshPathBake.RankOf` and size, reranked after each priority sweep. Every
bake's owner shares one `JobPeers` (`DisplayOrder`, at `JobUrgency.Backlog`, as
the floor judges' owners are), so the residencies'
bakes are one queue to the player: of their next jobs, readbacks and then
answers in arrival order (the GPU budget already weighed the residencies'
takes), then the stage whose group ranks first on the display, a group in
view in a residency the display shows ahead of every other, each side by its
priority times the residency's display weight (`SdfMeshPathBake.Weight`). Under this fair share, visible near groups bake and land ahead of unseen backlog groups.
Each group stage is a `StageJob`; a completed batch's readback is a
`ReadJob`, its one holder from the frame's completion, whose first unit copies
the samples and releases the slot and whose later units decode the batch's
lattices a few a unit (`CompleteFrom`); each floor judgement is a job of a
second owner, run after the one before. A refinement that finds no room is
submitted with its group's admission (`JobAdmission` over the group's owner,
the slot kept). Every job settles into the bake's channel, drained where the
frame prepares (`JudgeFloors`), which installs declined verdicts and runs a
faulted or cancelled job's cleanup (`BakeJob.Discard`). Retiring the bake
disposes its owners and channel; the host's settlement discards the rest,
and a stopped client cancels its unread readbacks. The demand measure is the
frame's offload (below). The plan ahead is a snapshot and a publication: the
thread that starts the composition's build (the frame's, or its pack lane)
takes the bake's gate once to snapshot what a plan reads
(`SdfMeshPathBake.PlanAhead`: the generation, the held program claimed, each
group by its place with what it stands at), which the composition hands the
build as its observation (`ISdfBuildObservation`); the build's last step plans
from it off the gate and publishes the plan (`Publish`), which the gate's next
holder installs before the restart that adopts the program reads it.

A stage's long actions are resumable work (`IResumableWork`), which the stage
runs as far as its unit's `WorkBudget` allows and carries from a resume point
to later units of its job (`SdfMeshPathBake.Advance`, `StageJob.Carry`), each
with the one-shot call's output bit for bit: a bound's classification
(`BoundsDescent`, between runs), the contour's extraction
(`SdfContourExtraction`), a material round's answer and points and the cut's
build (`SdfMeshMaterialCut.Answering`, `Writing`, `Building`), the merge, the
split and a level's collapse (`SdfMeshPlanarMerge.Merging`, `Flattening`,
`SdfMeshChunks.Splitting`, `PieceLevelling`, `SdfMeshCollapse.Levelling`, run
through `SdfMeshPathBake.SimplificationStage`), a store entry's read and
decode (`SdfMeshLibrary.Load`, `SdfMeshStore.EntryRead`,
`SdfMeshStoreDecoder.EntryDecode`), a follower's renumbered take
(`SdfMeshLibrary.Taking`, `SdfMesh.Renumbering`), the surface rows' listing
and their rows (`SdfSampledLattice.BeginSurfaceRowsPlan`, `BeginSurfaceRows`,
an `SdfLatticeSteps`: the crossings' preparation phase by phase, its cells'
marks, sheets' closing, sign blocks, primed signs in forks of a few partitions
and crossing edges with their stepped sort, then the gradient samples' list),
which the contour's extraction runs through too, and a floor's trace judgement
(`SdfMeshTraceJudge.Judging`, its grids built in steps by
`SdfMeshTriangleGrid.Build`, run across a `FloorJudgement`'s units). A bound's
descent walks one box a run where no other thread would help it. The chained
landing and a final lattice's refinement plan also take resume points between
their actions (`Resume`).

A stage's report reads its span on its job's clock
(`SdfMeshBakeReport.StageClock`): each unit of a bake job reads its worker's
wall clock, CPU time and allocated bytes as it begins and ends, and the job sums
its units, so a stage a resume point carries across units and workers is
accounted as its units' own work and the done line's stages sum to true totals.

No pool worker takes the bake's gate: only the threads that prepare, take,
observe and describe the bake do. A stage's change to the bake's state is a
publication (`SdfMeshPathBake.Publish`), queued without a lock and applied
under the gate by its next holder at the outermost entry and release
(`ApplyPublications`, from `GateScope`), before the release settles the bake's
completion and publishes what it owes; a publication schedules its group's
next stage and never runs it, and after the bake retires whichever thread
finds the gate free applies what is left. What stays shared is lock-free: a
batch's tickets move by compare-and-exchange (`TryMoveTicket`), the program is
claimed as a sequence-lock reader (`ClaimProgram`, a restart holding the claim
epoch odd), a group's work count and releases are interlocked, the group
tally's lock is taken under the gate alone, and the bake's owners and channel
are opened and closed by interlocked exchanges.

A published mesh's restore (`SdfMesh.Restore`) runs on the library's pool
under one `Bake` owner per pool (`mesh restores`), a few in flight at once: a
job opens the entry and reserves its bytes, the read is asynchronous I/O
outside the pool (`SdfMeshStore.EntryRead.FetchAsync`) whose completion
submits the decode job, admitted for its peak, which decodes across its units
and publishes the planes resident or lost. A holder that needs the planes now
(`NeedResident`) takes over a restore waiting on a queued job and finishes it
itself; a cancelled or settled restore ends lost, never restoring for good.

Measured on the pair desktop (16 threads, RTX 4070, shared with other agents,
so these are relative readings of a loaded machine): cold bakes of the
official world with an empty `--cache-dir`, `bake-work`'s `pool` read by
`world.residency` after `world.wait bakes`. Before the fixes, 163,452 and
201,736 units ran, 82% and 84.5% of them past the bound, the longest 10.8 s
and 16.4 s, both the crossings stage (`ChooseSurface` into the surface rows'
listing, whose sheet closing alone ran to 14 s); the floor judgement, on its
own owner, ran to 22.4 s. Two thirds of the units ran 2.0 to 2.25 ms (a unit
returns at its first resume point past the bound), which the grace now leaves
out; 14% ran past 2.5 ms and 126 past a second. After them (the surface rows,
the floor judgement and the bound's descent resumable, the contour's and the
crossings' steps calibrated to a few hundred microseconds), 289,978 units ran,
6.1% past the bound and its grace, the longest 3.6 s, with the SdfVm suite
sharing the GPU lease. An earlier after-run with coarser steps read the
longest units' CPU beside their wall time: the multi-second ones that are
work are a final lattice's refinement plan (`SdfSampledLattice.Plan`, to
3.96 s) and the split stage (`SdfContour.Finished` with `DecideMaterials`, to
1.95 s); the rest were waits of a few ms of CPU, the store's synchronous write
of a finished mesh (`SdfMeshLibrary.Store` into `SdfMeshStore.Write`, to 52 s
on that desktop's disk) and an inline checkpoint write once the store's
writer is `SdfMeshStore.MostPendingWriteBytes` behind. The done line's
stages, read on the jobs' clocks, sum to about a third of the process's CPU
(500 s of 1,533 s), where they had summed to hundreds of thousands of
seconds.

The done line names where units held their worker past the bound and its
grace: a unit runs as segments (its step, each resumable work it advances,
the continuation that runs once one ends), and an over-bound unit is counted
under its longest segment, a work by its type and, where it names its phases
(`IResumableWorkPhases`), the phase of its longest stretch between resume
points. `over-bound-steps` lists the five that held a unit longest and
`over-bound-most` the five that ran most units over, each with its count and
longest unit. On the 4070 a cold bake of the official world holds 8–9% of its
units over the bound. The longest are the actions that run whole: the
refinement's plan to 3.1 s, the split to 1.8–2.5 s, the surface's choice to
1.3 s, a stage's `Run` to 0.6 s and the contour's continuation to 0.5 s. Most
are resumable work overshooting by tens of milliseconds: the refined
contour's extraction (about 11,000–12,000 units, to 46 ms), whose vertex
placement holds about 9,400 of them to 33 ms, about one a refined contour,
which forks sized by time down to a cell a partition left as they were, so
the stretch is the placement's setup rather than its forks,
`SdfLatticeSteps` (about 3,200, to 57 ms), `BoundsDescent` (about 2,500, to
57 ms), `CompleteFrom`'s continuation (about 1,500, to 185 ms) and the
diagonals (about 1,400, to 33 ms). The collapse reads its budget before
every place it tries, since sixteen of its places could hold a unit for
seconds.
Its known limits: the actions still one unit each, measured above or below
a second (the refinement plan, `RefineNear` to 2.8 s, `RefinePlanned` to
0.95 s, the split stage's `SdfContour.Finished` and material decision, a
contour's crease projection to 0.48 s, the sheets' second pass's `Revisit`
list, a mesh's construction check in `new SdfMesh`, a cluster split's sort, a
checkpoint's and a sample set's read); the finished mesh's store write,
which should move to the store's writer as the checkpoints' did, with a
restore that finds no entry yet ending lost; a load sharing another group's
read, which re-queues its unit until the read's turn is free rather than
waiting off the pool; and the locks still shared below the bake (the
library's gate, a restore's and the restore queue's), each held briefly. A
cancelled stage runs no further resumable work once its unit reaches its next
`Advance` or `Resume`, and otherwise stops at its unit's bound, since a
`WorkBudget` carries no cancellation.

### The presentation on the pool

**The frame's offload.** A fork of one partition the frame opens
(`JobPool.Open`) is work it starts and joins later, at `Frame` class: a worker
takes it before any background unit, the opener asks `JobPool.HasRun` or
`TryJoinFinished` without waiting, and its join takes the partition itself
when no worker has, so the frame never waits on a worker that has not started
it. Its slot is held until the join. The bake's demand measure is one, posted
as the frame's tier decision ends and joined by the next `PrepareFrame`
(`DemandMeasure`), and so is the host residency's pack beside the readers'
capture rounds (`SdfWorldResidency.PackAhead`). `JobLane` is left to the
simulation step's own thread (`WorldStepThread`).

**Background jobs.** Each lands through a channel its consumer drains at the
install point it polled before, and a pool no host hands is the process's one
offline pool (`JobPool.Offline`, which `SdfMeshJobs.Offline` is):
- *The composition's program build* (`SdfCompositionFrameSource`, `Bake`): link,
  build, pack, validate, delta and the bake's plan ahead from the snapshot its
  start took (`ISdfBuildObservation`), a step at a time (`ProgramBuild`),
  drained where a capture adopts (`AdoptBuild`). An offline
  capture finishes the steps no unit has run on its own thread.
- *The mesh region's packs* (`SdfMeshRegionStore`, `Bake`): a landing's and a
  replacement's words, a few slices a unit (`LandingJob`), drained under the
  store's gate where a pack is taken (`TryTakePackedLanding`, `TryExchange`,
  `ReapExchanges`); a store that goes stops a pack, waiting for the unit
  writing at most.
- *The presentation query field* (`WorldPresentationField`, `Bake`): a step a
  unit, each step's document reads recorded on its own thread and joined,
  drained at `Adopt`; a pick that must answer from the first field finishes
  the build on its own thread.
- *The look compositions* (`WorldLookCompositions`, `Bake`): a composition or a
  warming a derivation a unit, drained where the owner reads what landed
  (`Landed`, `Mark`).
- *The minimap's ground* (`WorldGroundWindow`, `Bake`): a batch of tiles a unit
  forked across the workers, nearest the focus first, settling with a drawing
  whenever the map's drawer answers one; following the focus lands it and
  sets the derivation going again.
- *A far product's build* (`WorldScreenBinder`, `Bake`), drained once a
  reconcile (`PublishFarProducts`).
- *Response preparation* (`WorldFramePresenter`, `Lighting`), a few
  row-and-creation pairs a unit; it lands nothing but the compile caches.
- *A static template's preparation* (`WorldRigidAssets`, `Bake`): a relieved
  creation's template emitted into a builder nothing renders, so the source
  tiles its emission derives are held before a composition asks for them
  (`WorldPlacementStamper.PrepareTemplate`), drained where its emitter answers
  whether its next emission is prepared (`TryPrepareStatic`). Until it is, the
  composition emits nothing and its frames go on with the program they hold
  (`ISdfSceneEmitter.TryPrepareEmission`,
  `SdfCompositionFrameSource.PreparingWaiting`); the pool's cancellation stops
  the derivation.

The presentation's consumers share one owner per kind on a pool
(`WorldClientJobs`), and a consumer's channel lives while it has jobs in
flight.

**Forks.** The mesh audit's loops, the map's scatter cells and a tool's ground
(`WorldGroundHeights.Derive`) fork through `PoolFork`; a relieved creation's
source tiles fork on the pool whose worker prepares or emits them, or, for an
emission no preparation answered (an offline capture), on the pool the
emitting frame hands, at `Frame`.

Its known limits: a far product's store read, a camera's open and its
graph's teardown stay on the runtime's pool, as I/O; the `world.map` verb
draws on a thread of its own, as a verb-driven tool; units still past 2 ms (a
far product's build, a minimap tile, a query field's emission, a template's
preparation); and a job does not run
in the execution context it was submitted from, as the tasks it replaces did,
so an ambient scope (a scoped diagnostics sink) does not reach it.

### The host and runtime on the pool

One-off work shares its pool's owner of its class (`JobPool.SharedOwner`), in
submission order and awaited (`JobUrgency.Awaited`). `TaskJob<T>` (`JobPool.Run`) is one-off work whose outcome
is a task: one unit, which a thread that would otherwise wait for the outcome
runs itself where no worker has started it (`TryRunHere`), as a fork's owner
takes its own partitions; a cancel withdraws it unstarted, and a cancel of one
a worker runs (the pool's settlement at shutdown included) cancels the token
its synchronous work was handed, so a compile's tool is killed rather than
waited out.
`BackgroundJob.OnSettled` lets a job whose handoff is its own, not a channel's,
complete it as it settles, and a cancelled one finish or release what it holds.
A process whose host composed no pool runs on `JobPool.Offline`, made at first
use (`SdfMeshJobs.Offline` answers it). Below the host, `IBackgroundJobs`
(`Puck.Abstractions.Jobs`, which `JobPool` implements through `WorkJob`) takes
resumable `IBackgroundWork` at a background `JobClass`, run one `BackgroundUnit` at
a time under the class's shared owner, with an `IBackgroundTicket` that
cancels it, carries a unit's fault, and reclaims it: cancels it and waits at
most for the unit a worker holds, after which the owner runs the rest itself.

- **Builds.** `BackgroundBuild<T>` is a one-unit `TaskJob` at `Bake`
  (`Lighting` for the source watch's stamp reads, `DependencyWatch`), with its
  contract kept: `TryTake`, `Cancel`, `CancelAndWait`, `Retire`, `Detach`,
  `WaitOut`. `WaitFinished` runs a build no worker has started on the waiting
  thread; a pool worker waiting on an asynchronous build runs the pool's work
  until it completes (`JobPool.HelpUntil`), giving up its unit's background
  permit meanwhile, since the build's continuations resume on the pool. Each owner names its pool: the pass-pipeline cache's
  (`GpuPassPipelineCache.Jobs`) for render nodes' graph and preview builds and
  an SDF residency's pipeline sets, reloads and specializations
  (`SdfWorldPipelineCatalog.Jobs`); the server's for rebuild preparations,
  reload cuts and document admissions; the host's for seat prediction
  populations and the source watch; the compiler's for a view graph's source
  loads. `GpuBuildCache` has no turnstile: the pool's workers bound its
  creations, and a holder that blocks for a value builds it itself where no
  worker has.
- **Steps.** An asynchronous build's start runs in its job's unit, and each step
  between its awaits is a one-unit job of its pool's shared owner at its class
  (`JobSteps`): the start and every step name their pool and class on their
  thread, and an await written `await work.OnJobs()` (in place of
  `ConfigureAwait(false)`) queues the step that follows once what it awaits
  completes, so only that queuing runs where the completion lands (the
  runtime's thread pool, an I/O completion, a waiter's thread). Every await in
  the builds' code is one: a render node's graph and preview builds, the
  package passes' builds (`PassPipelineBuild`, the SDF world's and sky's passes,
  the overlay's), a residency's reload, specialization, on-demand pipelines and
  table waits, `SdfShadePipelines`, `SdfShadeKernels`' compiles,
  `SdfKernelTreeLoad`'s compiles and `GpuBuildCache`'s lease wait. A canceled
  build's discard is a step too (`JobPool.RunAfter`, from
  `CanceledBuild.DiscardAsync` and `RetiredBuilds`), at the build's class. A
  step the pool's settlement cancels runs on the settling thread, so an
  awaiting build always reaches its end and a discard always runs.
- **Disposals.** `GpuImageLeases`' disposer is a disposal sweep, a `Bake` job
  disposing a few objects a unit. `DrainDisposals` takes it back; a sweep the
  pool's settlement cancels disposes the rest on the settling thread.
- **Compiles.** `ShaderCompiler.CompileAsync` and `CompileOutputAsync` are each
  a `Bake` job whose unit holds its worker while the DXC tool runs.
  `ShaderCompileTurns` is gone: its turns are the pool's workers. A tool's run
  is a processor's work done in another process, so the worker it holds is the
  processor it takes, and the pool's worker count and cap keep the tools to the
  processors the frame, step and audio threads leave. Treating the run as I/O
  (launch, free the worker, resubmit on exit) would let tools run unbounded
  beside a busy pool, the starvation the turnstile existed to prevent. The cost
  is a unit past the bound for the tool's run, which `UnitsOverBound` counts;
  the frame's forks run on the other workers meanwhile. A tool a pool worker
  starts runs at normal priority. The synchronous `Compile` and
  `CompileOutput` run on the caller, so a load inside a build never waits on a
  compile job no worker has taken. `SdfKernelTreeLoad`'s job reads and plans the
  carried sources and submits each compile, shortest recorded first.
- **Previews.** `WorldServer.TryStartReflowPreview` is a `Lighting` `TaskJob` on
  the server's pool.
- **Navigation.** `NavigationRuntime` takes the pool as `IBackgroundJobs`. A
  domain's bake or rebake (`BakeJob`) and a goal field requested ahead
  (`GoalFieldJob`) are `Bake` work that resumes a cell or a node at a time,
  each with its own scratch, walking cells in one order. A read that needs
  either reclaims it and finishes it on its own thread, so what the tick reads
  is the same at every tick for any worker count. A runtime given no pool bakes
  at `BeginBakes` and derives a requested field at its read.
- **Forks.** `ManagedFontAtlasGenerator` rasterizes its cells through
  `PoolFork.RunRanges`.

Its known limits: a compile's own asynchronous core
(`ShaderCompiler.CompileCoreAsync`, `CompileOutputCoreAsync`: its tool's run,
its output's reads and its cache's writes) is awaited synchronously by the
worker its job holds, and its continuations still run on the runtime's thread
pool meanwhile; and a canceled build's cancellation callbacks
(`CancellationTokenSource.CancelAsync`) and its wrapper's tail run there, as
plumbing that does no build's work. Read `UnitsOverBound` and `LongestUnit` of the shared `Bake` owner on a
cold boot, where compiles and driver translations are single units past the
bound. A replay's, a browser table's, a bench server's and a seat
prediction's population have no navigation pool, so their bakes run where
asked (the prediction's inside its build's job). A navigation bake the pool's
settlement cancels is not submitted again; a later read finishes it. Document
admissions and the source watch's stamp reads stay pool units though they read
files, since their stats and parses are the cost.

### The analyzers

**SCHED001** (`SchedulerAnalyzer`) reports CPU work started or sized beside the
pool: `Task.Run`, a task's `Start`, `TaskFactory.StartNew`, any `Parallel`
member, `ThreadPool.QueueUserWorkItem` and `UnsafeQueueUserWorkItem`,
`HostThreads.Create` and `Start`, `new Thread`, and a read of
`Environment.ProcessorCount`. It passes inside `Puck.Hosting.Jobs`, inside
`PoolFork`, whose fork falls back to the runtime's thread pool for a thread no
pool runs (at most a helper for each other processor), and inside
`HostThreads`, and inside a member, a local function or a lambda marked
`[OffPool(reason)]` (`build/OffPoolAttribute.cs`). `Directory.Build.props`
holds every runtime project to it (the projects `PuckHotPathRule` holds); the
tools and the test assemblies are not held. A silo row's checkpoint encode and
a federation projection's detached composition run on the pool as `Bake` units
(`WorldSiloHost`, `WorldProjectionFeed`). What stands beside the pool names its
reason:
- *I/O* (`OffPoolReason.Io`): a far product's store read, a camera's open and
  teardown, the adapter telemetry's open, the iteration clock's line, the mesh
  store's directory listing (`SdfMeshStore.EntrySetOf`), the shader core
  broker's answer reader, the authority store's checkpoint retirement, the
  extension host's worker, connections, embeddings and observations, the
  issuance exchange, the peer host's listener and accept loop, the remote
  authority's observations, acknowledgements and intent pump, the reload
  door's explanation, and a World's boot-time code identities and early device
  bring-up, which start before the host composes its pool; and beside the host,
  the telemetry exporter's shutdown flush, the blob events' function, the
  console's writer, the update stager's downloads and the install lease's poll,
  the peers' accept, listen, read and stream loops and the request lane's
  worker, the camera scan, the Linux HID readiness wait, the screen capture
  feed's callbacks and disposal, the silo's control-session close, its stdin
  reader and its store's publication queue.
- *A dedicated thread* (`DedicatedThread`): the audio render thread, the code
  warmer, the fence watch, the GPU memory provisioner, the stack lane, and the
  machine tape's image and digest captures (`WorldMachineTape.Start`, `Seal`),
  which wait on the machines' own threads and then encode or hash on the
  runtime's pool; and the machines' workers (one dedicated thread per screen machine) and their host contract probe's
  stress threads, the gamepads' and the Xbox acquisition's loops, the lamp
  legend's driver, the WASAPI render and capture threads, the camera graph's
  worker, a recording's encode and write threads, mimalloc's owner thread, the
  definition serializer's warmer, the launcher's background threads, and the
  request lane's unavailable callback, which may dispose the lane and join its
  worker.
- *A tool* (`Tool`): `WorldDiagnostics`' reports and coincidence scan, each
  evaluated within its answer's deadline (the witness reads fork on the pool),
  `host.memory`'s walk, `world.map`'s drawing, a frame capture's encoder, and
  the irradiance volume's receiver readback for the probe verbs
  (`SdfMeshIrradiance.CpuQueryReady`), the agent harness's participant and the
  `.puck` language server.
- *A reading of the machine* (`MachineReading`): `ForeignLoad`,
  `ReadingProvenance.ThisMachine` and the benchmark report's processor count.

**The lock sweep.** `puck scan --only locks` records, beside each lock site,
each call that blocks while a `lock` statement holds its lock (`held-wait`) and
each `lock` taken inside another (`nested`). Over the migrated projects it
records two of the first and fifteen of the second. Each nesting keeps one
order wherever it is taken: a restorable mesh's gate before the idle queue's
(`SdfMesh.Restore`), a probe client's before the shared bottoms'
(`SdfMeshProbeGpuWork`), the memory account's sample and availability gates
before its own (`MemoryAccount`), and the audio director's before its mixer's
(`WorldAudioDirector`). The demand measure's join (`DemandMeasure.JoinMeasure`)
holds the measure's gate across the pool's join, so every joiner returns once
the measure has run; the frame thread's polls (`Running`, `MeasureCollected`)
try the gate and answer "not collected" while another thread joins, rather than
waiting out its join. `VolumeWords.Reclaim` under the irradiance volume's gate
frees storage and does not block. The sweep is syntactic, so a wait or a
nesting reached through a call, or under a `Lock.EnterScope` scope, is not
seen; the lock rules are the build gate.

**LOCK001 and LOCK002** (`LockHoldAnalyzer`) hold every runtime project
(`PuckLockRule`). LOCK001 reports a `lock` statement whose body blocks: a call
WAIT001 reads as a wait, a member of the door that waits (`HostWaits.Settle`,
`Join`, `Wait` and the rest; `ThrowIfPending` and `ClaimConsumer` read its
standing and do not), or a call into the compilation's own methods that
reaches one at any depth, named with the chain it takes. The waits that give
the lock back (`Monitor.Wait`, `HostWaits.OnCondition`, `IdleOnCondition`,
`OnDelegatedWork`) pass, and so does a lock marked
`[HeldAcrossWaits(reason)]` (`build/HeldAcrossWaitsAttribute.cs`): one that
serialises a span of work that waits, where no thread the span waits on takes
it. Three are: a world's authority gate (`WorldServer.AuthorityGate`), under
which a tick runs and waits on its joins and on the rows it reaps, whose
threads take their own rows' gates; a machine worker's lifecycle lock, under
which load, eject, lend and disposal drain the worker, whose work items never
take it; and the install registration's process gate, whose registration
polls a file lock only other processes hold. The rule found two waits it
removed: a remote authority replaced under the authority gate waited for its
intent pump's cancelled worker to end on its socket (the pump's disposal now
cancels and lets go, and the last of the worker and its owner disposes what
they shared), and the mesh probe's gate held a scene upload's disposal, which
settled a cut that had already ended (`Retire` releases one with nothing to
settle). LOCK002 reports two locks taken in both orders, directly or through
calls, a field or property naming each; the engine has none. Both read only
their own compilation: a call into another assembly blocks only where it is a
wait by name, and a lambda's body is read as running elsewhere.

## The parallel tick's contract

The rules every partitioned phase (T2 to T4) is checked against:

1. **Fixed partitions independent of the worker count**: contiguous runs of an
   order the tick's state alone decides (kit bodies along the Hilbert curve of
   the ground plane, by position and slot, `KitPartitionSlots` to a partition;
   rigid bodies and seats for the crossing scan by index, 32; snapshot rows,
   256). Which thread runs a partition is dynamic; which elements it holds is
   fixed.
2. **Declared read epochs, with every read cache prepared.** Each phase names
   what it reads and guarantees nothing it reads is written during it. The
   arena is read-only inside every partitioned phase, and every cache it builds
   lazily on a read (`StateArena.CellSlotAt`'s positional arrays) is built on
   the forking thread first, through a `PrepareReads` the first phase that
   reads a linked row adds. Every write a partition would make goes into a
   partition-owned log replayed at the join.
3. **Partition-owned scratch**, retained between ticks, never indexed by the
   thread ([per-job scratch](#per-job-and-per-partition-scratch)). A rigid
   body's step writes none of `WorldColliderSet`'s working state: its pass,
   side and ride masks and their excluded sets are set only by `HoldPasses` and
   `ExcludeRideSupport` on the serial path, and a rigid body opens neither.
   `FixedStaticContactSolver` is three values and `FixedFieldContactSolver`
   holds configuration and its sharded sweep ledger. Every `IContactField`
   query takes the `ScratchContext` its caller owns: a rigid partition's, a kit
   partition's (its `ProducerWork`'s), or on the serial path the population's
   (`WorldPopulation.SerialScratch`), which a body reaches through
   `WorldBody.BindScratch`. The candidate lists (`FixedStaticContactField`, the
   ride search's) are borrows of it, the scatter composition memo
   (`WorldScatterContact.Query`) is kept per context, and `FixedFieldPartition`
   narrows by walking its grid with no list (`FixedColliderGrid.TryWalk`). A
   pass off the tick that runs to completion on one thread (a navigation bake,
   `WorldWalkReach`) borrows from `ScratchContext.OfThread`.
4. **A stable commit order**: the join merges partition logs in partition order
   (for kit bodies, the curve's), then runs the serial partition, simulated
   bodies before local seats, as `WorldPopulation.AdvanceSimulated` and
   `AdvanceSeats` run. A phase that throws rethrows its lowest failing
   partition; what partitions that ran wrote before it is not ordered, so a
   faulted tick is not replayed.
5. **A fixed order for slot allocation, key minting and draw order.** Pool
   claims and key minting run only in serial phases; draw order is positional.
6. **Snapshots only at publication boundaries**: `EmitSnapshot` runs once at the
   step's end, after every join.

Kit bodies whose step is local already advance in fixed partitions
(`WorldBody.StepIsLocal`, `WorldPopulation.Partitions.cs`, which holds the
invariant); a kit body whose step writes state stays serial, and partitioning
it is a State and Server redesign (a journal per partition, foreign effects as
proposals applied at the join, the selector barrier at the join) with its own
review. Rule evaluation stays serial. Both transactional kit-body partitioning and compiled body motion (`CompiledBodyMotionProgram`, whereas rig drivers already resolve signals at compile time via `CreationRigDriver.Kind`) remain deferred on measured evidence: combined body motion takes roughly 0.2 ms of a 1 ms tick on the gallery route with rules leading, and no world currently has a creature crowd where kit steps dominate. Proof is by `puck test --reproduce` and
a recorded oracle: the same document and input give the same state hash
whatever the worker count.

## Per-job and per-partition scratch

`Puck.Abstractions.Memory.ScratchContext` holds, for each
element type, a stack of buffers by nesting depth. A borrow takes the next
depth's buffer, grown when too small and kept afterwards, so a warm context
allocates nothing. Two borrow forms exist:

- `Rent<T>(length)` is a fixed span, zeroed.
- `List<T>()` is a growable span with a logical length. It supports `Add`,
  `AddRange`, `Append` (unspecified contents), `Truncate`, `ToArray`, and a
  `Span` over the written elements.

Both are `readonly ref struct` handles taken with `using`. The handle holds
only its depth and a serial, and the list's count lives in the context. A
mutating call on a `using` variable therefore never acts on a silent copy. The
invariant is last in, first out per element type. Ending a borrow out of order,
twice, or after `Reset` throws, and a list handle used after its borrow ended
throws `ObjectDisposedException`. The counts of leased elements
(`LeasedElements`) are load-independent.

Who owns a context:

- **A partition index or a job slot** owns one and keeps it between runs. The
  arena's `ArenaScratch` is such a context, owned by its arena and so by the
  arena's single writer. A fork body borrows from the context of its own
  partition index. Nothing is shared across partitions, so the parallel tick
  shares no allocator state, and no thread-local cache exists on the tick's
  path.
- **A single-threaded compile or layout pass** borrows from the calling
  thread's context (`ScratchContext.OfThread`). Examples are the SDF field
  graph's `Admit`, the structural key of a large node, and scatter generation.
  That context is never used on the parallel tick.

What C# cannot enforce, and no wrapper pretends to:

- A `Span` taken from a borrow can outlive the borrow. Within a method, read
  each borrow's span only while the borrow is open, and write no span into a
  field.
- A borrow ends before return, transfer, growth or reset. Growing a list moves
  its storage, so take a list's `Span` again after each `Add`.
- Elements past a list's count, and the contents of `Append`, are whatever the
  buffer last held. A result read from them is nondeterministic (rule 4).

A result that outlives its job (a landed probe block) is not scratch: its
ownership moves to the consumer at landing. Large reference-free storage is
`OwnedBuffer` under the account, and `RentedArrays` remains the shared pool for
a buffer handed between owners. The first shared cache (variable temporary
buffers under a short lock and an aggregate byte limit) waits for a measured
need, and none of the consumers above has one. `Puck.Maths.BitSpan` and
`BitWords`' whole-word `And`, `Or`, `AndNot` and `Xor` give a borrowed
`ulong` span set semantics without a hash set.

---

[Engine manual](../README.md) · [Reference](README.md) · [What remains](../plans/bake-and-residency.md)
