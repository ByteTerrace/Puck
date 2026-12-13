# The engine job system

One scheduler for frame-critical work, the deterministic parallel tick, background bake and GI, and bounded waits (`PresentationRate`, `JobPool`, `WorldStepThread`, `HostWaits`).

## Frame-thread measurements

Read on the Steam Machine (RADV, Vulkan, 12 processors, `gallery-quick` paced):
- Produce runs 6.2–11.4 ms an iteration by chapter, led by capture, record and pump; the tick's parts are led by rules (0.5–0.7 ms), then delivery and machines.
- Every capture and prepare during produce has cause `host`, one an iteration; no freshness, scheduled, owed-upload or consumer-minimum capture runs.
- Gen0 and gen1 collections run at about 450 each in 80 s, gen1 suspensions averaging 8.5 ms with a p99 of 41 ms, and twelve of 20 ms or more. About 1.8 MB is allocated an iteration process-wide against 27 KB on the frame thread: the job workers allocate the rest (step 2).
- One more nested view costs about 0.27 ms of produce.

Owed: the same readings on the RTX 4070 under D3D12, and the marginal cost of one more stepped world, which needs a live multi-world composition to read.

## Build order

1. **Lift slow steps and frame-thread breakdowns.** Fix the lift chapter's 0.6–0.8 s steps at their cause. A door swap under the analytic contact set now re-probes only the rigid bodies the changed rows' colliders can reach (`WorldPopulation.InstallResponseSolids`), with a solid or line-of-sight field beside the set and with a change the sleepers already owed settled first; a world with contact spaces whose placement moves, or a field contact provider, still wakes every body. A rigid body's surface slots name a static collider by its row and its ordinal among that row's colliders (`IContactField.SurfaceIdentity`, `WorldColliderSet`), so a swap that changes the door row's colliders leaves every other row's warm start standing. Per-session state delivery on a door swap follows only the changed rows (`WorldSessionSink.DeliverState`, `WorldDeliveryCursor.FrameMoved`): the frame check reads the rows the store names as moved since the audience's frame was proven; a run of holdings moves and value installs, however many since the audience was last asked and in any order, is adopted into the audience's definition row by row (`WorldDisclosureImages.TryReadSourceRun`, `AdoptHoldings`); the placements section is digested over a tree of its rows' digests that a holdings move takes over (`PlacementRoot`), folding only the swapped rows' paths; the scene identity takes the frame's new digest and re-reads only the moved rows; and the placement delivery compares only the ordinals the swaps replaced (`TryAdvancePlacements`). The gallery route's lifts step in 45–90 ms on the Steam Machine (delivery and publish lead each step, beside one gen1 collection), with no in-chapter step past 100 ms; the produce parts sum to 93.5–95.5% of `produce-work` less its GPU waits, the arcade chapter short of the 5% bar. *Check:* `puck benchmark --headless --route gallery` (its chapters ride three lifts) shows no hundreds-of-ms step; produce parts sum within 5% of `produce-work` with GPU waits separate.
2. **Per-frame allocation cuts.** Eliminate per-iteration managed allocations on frame and background threads named by the `gc-verbose` trace (including on the 16 GB RTX 2060 during motion and cold bake). Lower `System.GC.ConserveMemory` only if LOH compaction dominates pauses; never switch GC mode to mask churn. *Check:* 20–28 ms GC pauses disappear on the benchmark route.
   - **Cut: the job workers' churn.** The gallery-quick reading on RADV (about 1.8 MB an iteration process-wide against 27 KB on the frame thread; 449 gen0, 453 gen1 and 12 gen2 collections in 80 s) and the World's sampler named the workers' `Boolean[]`, `Slot[]`, `Int32[]`, `(StateBinding, WorldStateConversion)` dictionary nodes and `StateCell[]`. `puck host allocations` on the RTX 4070 put all five on one path: response preparation (`WorldPlacementStamper.ResponsePreparation`, a `Lighting` job) emitted each of the official world's ~460 responding row-and-creation pairs with fresh document colors, so each installed a `WorldStateMirror`, a whole arena of the document's state (`WorldSlotLanes.Seeded`): 11.0 of 11.8 GiB sampled in a boot's first two minutes. A preparation now reads every pair's colors through one `WorldBakedColors.Of`, one arena however many pairs; the whole job now samples 0.19 GiB. The contour's neighbour-crossing gather no longer boxes the struct lattice per vertex (`SdfDualContouring.GatherNeighbourCrossings`, 42.6 MiB in the same two minutes, none after), reading its refinement through `ISdfContourLattice`.
   - **Read** on the RTX 4070 under other agents' load, one fresh World each, Vulkan, gallery-quick: process allocation 6.1 → 0.15 MB an iteration over the route and 4.97 → 0.33 MB through the boot; 263 → 10 collections over the route (gen1 263 → 9, gen2 25 → 1) and 178 → 35 through the boot; summed pause 5.4 → 0.15 s over the route. The frame thread reads as before (21–260 KB an iteration). Pause times on a loaded desktop are relative only; the clean pause reading is the Steam Machine's.
   - **`puck bench world` shading edit.** Its 24.54 MB against 23.31 MB is no code change: 7db16fafcf, b1c7d57ee9 and c7e33263c6 each read 23.31 MB at 16 processors, 7db16fafcf and c7e33263c6 each read 24.54 MB with `DOTNET_PROCESSOR_COUNT=12`, and c7e33263c6 reads 23.47 MB at either count with tiered compilation off. The lane meters the calling thread over eight edits after one warm-up, so it reads how much of the edit's code has tiered up, which the processor count moves; the difference is mostly `System.Single` boxed at Tier0 under System.Text.Json's property writer as the creation's canonicalization serializes the document. Compare that row only at one processor count. Quiet-tick allocation stays zero.
   - **Cut: the route's first ticks, the shading edit and a fresh build's boot.** On the RTX 4070 the step thread's due lists, the delivery scratch and the seat driver's mirror all landed on gallery-quick's first ticks after its paused boot, not per tick. A due list's first build sampled 89.1 MiB on the step thread (42.4 MiB under `RuleSchedule.Build`); a schedule is now derived on the thread's scratch and allocates its own arrays alone, a schedule derived again for a new fact epoch comes back as the one held when it names what it named, and a due list whose schedules all stand starts over in place (`RuleDueList.TryRestart`). On 80 rules the first build's tick allocates 878,504 bytes where 1,226,552, an epoch-moving tick 106,464 where 580,032, and a schedule 208 where 1,880. `WorldDeliveryRows` regrew the first tick's whole-cells delivery (25.8 MiB of large `DocumentCellDelta[]`) after letting the attach's scratch go; a delivery now borrows its scratch from a few every sink keeps and gives it back emptied, and a stream alternating a whole delivery with a few-cell tick allocates nothing (360,472 bytes a cycle before). The seat driver's body scale installed a second `WorldStateMirror` over the client's own authority (33.0 MiB of the first chapter's 39.9 MB `TickIngress`); it reads `WorldClient.StateMirrorFor`. The shading edit validated without building per-shape paths (`CreationCanonicalizer.ValidateAlone`, 76.0 MiB over nine edits) and canonicalized its creation twice; the compose boundary's row now carries its canonical hash (`WorldPrototype.WithCanonicalDocument`), and `puck bench world` reads 13.11 MB an edit where 23.31 MB (16 processors). In a boot, `WorldSearchCompilation.TryPlanAll` walked every frame rule's reads once per search job (3.18 GiB of the main thread's 8.57 GiB); it gathers them once (`WorldSearchCompilation.JudgeAccesses`), 0.10 GiB. `RuleCompiler.ShortCircuit` builds one output program (461.4 MiB at its site, 36.7 MiB after) and `RequireKind` spells its refusal only when refusing (182.2 MiB, 0.3 after). Beneath `RuleDataflow.WalkExpression` a boot samples 510 MiB where 1471.
   - **Left:** the windowed gallery-quick reading after these cuts (allocation by site, collections, chapter hashes against the base's), which the shared desktop's GPU did not admit. The route's 29 ms first-chapter pause: on the base, the first ticks' burst (the due lists, the regrown delivery scratch, the second mirror) was followed by an induced background gen2 (`InducedNotForced`, 3.7 s into the route) and a 57.5 ms foreground gen1 inside it (4.1 s); the induced collection is likely `MemoryAccount`'s authoring reclaim, which the chapter's lighting jump starts on a machine short of free memory, and the gen1 promotes the burst's survivors. Confirm on the Steam Machine. The relight's batch input rows (`SdfMeshIrradiance.BeginRelightGpu`) are already kept per batch state across batches (`m_freeBatches`); the 59.9 MiB of `UInt32[]` a drain sampled is up to four batch states each doubling to a drain's 8,192 probes of 924 bytes, all large objects, once per volume: growing them straight to a drain's size, or sharing them across volumes, is unmeasured. A fresh build's rule compilation still allocates about 3.1 GiB beneath `RuleCompiler.CompilePlaced` (`CompileInstructions`, `FoldConstants`, the bodies `ShortCircuit` interns) and 0.5 GiB beneath `RuleDataflow.WalkExpression` (`CompiledRule.CollectControls`, `MemberOperand.CollectReads`); an epoch-moving tick still walks every rule's dataflow and binds its sweep sets again before it keeps the schedules; the shading edit still normalizes and serializes its new row once for `WorldPrototype.DiffersInShadingAlone`'s shading-free digest, and copies every shape it normalizes; a portal screen's session mirror installs a whole `WorldStateMirror` of its destination at its first follow (32.7 MiB in a boot, `WorldSessionSceneEmitter.ResolveCamera`).
3. **S1 standing reading.** Read `world.rates` `burst` and `host.frames` standing at the debug world's `forecourt` and `gallery-arcade` to confirm no tick-meets-burst iteration exceeds 16.7 ms. On the Steam Machine none does (busiest iterations 12.0 and 14.4 ms, read while the moon still baked); owed on the RTX 4070.
4. **C0.6–C0.8 bounded waits.** Fence, device, present and image-acquire waits pass the door (`HostWaits.OnDevice`, `PaceOn` over `IWaitSlices`, `GpuTeardown`, Vulkan's acquire as slices), and the live requests and the synchronous seams over asynchronous work settle through it (`HostWaits.Settle`, `SettleResult`). Dedicated threads (GPU fence watchers, audio, capture and camera threads, pollers) idle as consumers (`HostWaits.Idle` over a handle, an event, slices or a period, `IdleAny`), so a watchdog slice that passes records no expiry. A lost device's rebuild resumes across iterations: while the adapter is absent the host polls it after each control phase (`DeviceLossRecovery.Poll`), backing off within the iteration's allowance and rendering nothing, so the console and the control phase run on until the device returns or `ReacquireBudget` ends the run. `WAIT001` holds every project under `src` but the analyzer and the generators: a runtime project to every blocking member, and a tool (the `puck` verb assemblies and the Post batteries, `PuckWaitRule=tool`) to its native waits alone. Its proofs read a completion tested on the path, an earlier exit unless complete, and a continuation's antecedent. Beside the door, the bindings and the lock-file polls (`FileLockWait.Acquire`, `ConfinedDirectory.AcquireLock`, `FileLock.Acquire`), four sites that cannot see the door are exempt, each with its reason: `Puck.Confinement`'s two install lease waits and the linked `build/` sources' git reads and delete retry. Left:
   - **Calibrate** the named budgets by measurement: `DirectXSurfaceCompositor.FrameLatencyWaitBudget`, Vulkan's `PresentWaitBudget` and `ReplacementWait`, `HostWaits.SlicedWakeLatency`, `GpuTeardown.Deadline`, `DeviceLossRecovery.ReacquireBackoff` and `ReacquireBudget`.
   - *Check:* armed `gpu.faults` device loss recovers across iterations with console responsive; minimized/occluded window keeps control gap within wait budget + pacer period; teardown past deadline prints no device-after-dispose errors.
5. **J1 pool and channels.** `JobPool` (`Puck.Hosting.Jobs`, `max(2, ProcessorCount - 3)` workers) has strict class order (`Frame` > `Tick` > `Bake` > `Lighting`) with a weighted fair share among each class's owners by urgency (`JobUrgency`), resumable bounded background units (2 ms), run-after dependency edges, pump-owned pollable fork operations, the hysteresis background cap while the frame thread works, per-consumer bounded `System.Threading.Channels` result channels, admission from the byte account and clean shutdown settlement, with the host loop wired to it ([the concurrency design](#the-concurrency-design)). The mesh bake runs on it ([the bake on the pool](#the-bake-on-the-pool)), and so do `BackgroundBuild` and every build through it, the pass-pipeline cache's creations, `GpuImageLeases`' disposals, `ShaderCompiler`'s compiles (`ShaderCompileTurns` is gone), `SdfKernelTreeLoad`, `WorldServer.Reflow`'s preview, `NavigationRuntime`'s bakes and goal fields through `IBackgroundJobs`, and `ManagedFontAtlasGenerator`'s raster fork ([the host and runtime on the pool](#the-host-and-runtime-on-the-pool)), the presentation's CPU work ([the presentation on the pool](#the-presentation-on-the-pool)), `WorldDiagnostics`' witness reads (a `Lighting` fork through `PoolFork.For`) and `WorldPackageDocuments`' loads (a `Bake` job). The scheduler analyzer holds it ([the analyzers](#the-analyzers)): SCHED001 refuses CPU work started or sized beside the pool in every runtime project but the holdouts, and `puck scan --only locks` names each lock held across a wait and each lock taken inside another. Left: cross-family review of that design, the holdouts' sites, the lock sweep as a build gate, and the bake's, the host and runtime's and the presentation's remainders (below). *Check:* cold bake thread count matches `workers + 3` plus dedicated I/O/audio/machine threads; `quit` mid-bake exits cleanly on both backends; first visible group bakes before unseen ones.
6. **T3 crossing scan partitions.** The boundary scan's selection, seam sweep and portal observation run in fixed partitions of 32 seats (`WorldBoundaryScan`): a partition records its latch changes (`WorldPortalOccupancy.Changes`) and its arrival-border releases as views over state it only reads, and the join makes them face by face, seat by seat, the serial scan's order; the portal gates, the crossing narration, the winners and the transfers stay serial. Owed: rank it against the serial tick cuts using the tick breakdown. *Check:* 40-seat fixture straddling boundary matches crossing log across worker counts.
7. **T2 rigid advance partitions.** The rigid step's probes (with each body's surface manifold) and its commits (with each body's finish) run in fixed partitions of 32 entity indices with partition-owned scratch, and the `FixedRigidWorld` solve runs island by island (`FixedRigidIslands`: the bodies a chain of manifolds through dynamic bodies joins, numbered by lowest roster body, each island's manifolds in the one sweep's order filtered), the islands forked as `Tick` jobs (`WorldPopulation.RigidPartitions.cs`). Serial still: `PrepareRigidStep` (its action state writes the arena's register lanes), the body pairs' manifolds (they write the shared partner index), the solve's opening and close, and the contact store. A pile is one island, so one tall stack still solves on one thread. *Check:* 200-rigid-body + kit-producer fixture matches hashes across `--workers` counts with 0 B median tick allocation.
8. **T4 silo and multi-world rows as jobs.** A master step's rows fork as `Tick` jobs on the silo's job pool (`--workers`) after the serial transfer drain, each reading its neighbours as of the previous collect, and the tick thread settles the wave in name order (`WorldSiloHost`, `WorldInstanceHost.StepInstances`). An armed cadence captures at most one row a master step, encoded off the step (`WorldSiloHost.CaptureRowsArmedByCadence`, `TryCaptureRow`). Every path into a row from outside its step crosses the row mailbox, but for the published intent batch, a prototype or content fetch and an extension runtime's operations, which take the gate on their own threads by design: a colocated intent, routed submission and route question each cross the destination row's mailbox (`WorldLocalForwardedAuthority`, `WorldServer.TryPostToTickThread`) and are resolved at its next tick boundary, where a submission's completion and a route question's task are answered (or at the boundary the destination's onward route leads to); a destination that froze for retirement with the request posted answers it with a refusal, and a traversal carries its hop count across each mailbox. *Check:* multi-row silo fixture matches serial per-tick hashes across worker counts and master step tracks longest row.
9. **Serial tick and produce cuts.** A body keeps its support answer across steps while its field's support stamp (`IContactField.TrySupportStamp`) and the contact-field version stand (`BodySupportMemo`); `SdfBoundsCache` answers a clearance reading (`IFieldBounds.TryClearanceBounds`) from a clear enclosing box over an isotonic program; a hand-written shape's gradient is its dual (`SdfFieldEvaluator.EscapeDuals.cs`: convex polygon, path, glyph, sampled region; the star and regular polygon are a formula with a generated dual), so no shape reads the tetrahedral stencil. Draw-record uploads were already change-only (the row journal, each record's word diff, `GpuRegion.WriteRuns`). Fact derivation compares only the slots written since its last read, every slot on its first read, after a wholesale reset and when the contact field moved, with a rotating sample beside them under checked notes (`WorldPopulation.CollectFactCandidateSlots`, [body-state-door](body-state-door.md) D9). Open: compiled motion, of which no form exists: the body step interprets `CompiledBodyMotionProgram`'s phased ops per body per step, and presentation gait drivers switch on their signal names per frame (`WorldGaitDrivers`), so a compiled evaluator (and a GPU transform kernel with program-derived bounds) is still to design.
10. **B1 GI CPU work as jobs.** The irradiance volume's CPU work runs on the pool as jobs of one `Lighting` owner in the volume's order (`SdfMeshIrradiance.Jobs.cs`): its scene build, its words' preparation, a diagnostic's scene, its windows' refill, its probe caches' upkeep, its probe scene upload's cut, and its trace run, the coordinator of its traces and relights. The trace run (`SdfMeshIrradiance.Trace.cs`, its batches in `SdfMeshIrradiance.TraceBatch.cs`, its placement's rounds in `SdfMeshIrradiance.Placement.cs`) is an explicit resumable state machine: every point where it blocked on a device answer (a batch's selection, a placement's first trace and each round of trials, a relight, a publish step) or on the caches' upkeep is a stage it parks at, holding no thread, behind the probe service's non-blocking `SdfMeshProbeGpuWork.TryFinish`; the answer's completion, on the pump or the service's teardown, wakes it (`SdfMeshIrradiance.WakeTrace`), which submits its next unit, and its listing and a batch's relights stop at the unit's bound and resume at the next cell or run. Results settle into one channel a staging drains as it begins and at `Publish`, and the parallel parts fork on the pool through an explicit target (`ForkTarget`, `PoolFork`'s overloads that name a pool and a `JobClass`). A lighting-converged frame waits on none of it: it builds its own scene, prepares its own words and refills its own windows on its own thread, and takes the trace run over where no worker holds it (a parked run, or a queued job, which it cancels) to drive the background run's yield and its own drain at `Frame`, within its convergence deadline and its pump allowance, handing what is left back to the pool; a run a worker holds leaves the frame answering waiting. The volume's disposal ends the run at once, mid-wait included, handing the answers its parts still write into to the probe service, which frees them as it is disposed; the pool's settlement cancels a queued unit and finds no job for a parked run. Unchecked: windowed wall-removal and draw-move stills against full retrace, and the run's units against the bound (`JobOwner.UnitsOverBound`): a listing's ordering, a drain pass's resort and a batch's acceptance each run as one stage.
11. **M3 native movers 4 and 5.** The arena's scratch leases natively; the journal is a native numeric record beside a managed root log in write order, which commit and rewind truncate at the same marks, so a rewind restores an overwritten text cell's exact reference; numeric columns are native, and a relayout adopts the rebuilt arena's column storage whole; and the tick's deliveries lend native register files and keep native copies. Owed: the check. *Check:* `puck bench world` unregressed; rule text-cell overwrite + `world.undo` restores exact text.
12. **Ordinary follow-ups (independent of J1):**
    - **Replay-burst hook barrier:** a fast-forward burst steps at most `min(FastForwardBurst, nextBarrier - completedTick)` ticks (`WorldReplayTape.FastForwardBurstBefore`), the barrier the earliest tick any hook must fire on: armed `world.wait` releases, `world.at` lines and schedule steps, capture rows and a test run's export, combined for the boot world by `WorldHostStep.NextBarrier` and asked of a silo row through `WorldInstance.NextBarrier`, once before the burst's first tick by `WorldServerStepShell.TryStep` and the instance waves.
    - The camera late-latch pipeline and the capture's CPU route for HDR on Vulkan are items 7 and 1 of the frame's architecture, which holds their designs and checks.

## The scheduler

The design J1 builds. `JobPool` (`Puck.Hosting.Jobs`) is the one pool:
`JobWorkers.Count - 1` threads, and at least one, in `JobPool.WorkerClass`,
behind the frame thread. It runs foreground forks by `JobClass` (`Frame`, then
`Tick`) with partition indices from each fork's own counter, one completion and
error policy (every partition runs, then the lowest-numbered failing
partition's exception is rethrown) and wake signals topped up rather than added
(`PendingWakes`), and background jobs (`Bake`, then `Lighting`) under the rules
below. The mesh bake, the irradiance volume's CPU work and the presentation's CPU
work have moved onto it, and so have the host's and the runtime's builds,
compiles, disposals, previews and navigation bakes
([the host and runtime on the pool](#the-host-and-runtime-on-the-pool)); what
J1 has left is moving the rest of the work below.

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
rules and the cap. The workers still stand at `HostThreadClass.Forked`, as the
step thread's lane does through the same constant, until the bake's run on them
is measured.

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
resumable units, each bounded in work (2 ms, a design parameter measured when
the pool lands), and a worker checks for higher-class work between units, so a
`Frame` or `Tick` fork waits at most one unit for every worker. J1 measures each
queued bake action's duration and splits those over the bound.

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
and the scheduler re-decides no rate.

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
  partition and every unit, and a worker joining a background fork runs untaken
  foreground partitions between its own, so a `Frame` or `Tick` fork waits at
  most one unit for any worker. A fork opened inside background work runs at
  that work's class, and one a foreground partition opens at a background
  class runs at the partition's class. A serial pool keeps one worker, which
  runs background work alone.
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
  action on the thread that settles it. A job settling into a full channel
  parks with it and enters in settlement order as `JobChannel.TryRead` makes
  room. A job may be submitted again once its consumer has taken it. A consumer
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

To calibrate (open question 3): `JobPool.UnitBoundMilliseconds` (2 ms),
`JobPool.CapRiseIterations` (60), `JobPool.CapRiseMarginMilliseconds` (1 ms),
`JobPool.LeastCap` (1), `JobPool.AwaitedShare` (4) and `JobPool.ShareLeadUnits`
(8). `JobOwner.UnitsOverBound` and
`JobOwner.LongestUnit` measure each owner's units against the bound, and
`JobPool.ReadScheduler` reads the cap, the permits and the queues. A unit counts
as over its bound only past `JobPool.UnitGraceMilliseconds` (0.5 ms) beyond it:
a job returns at its first resume point past the bound, so a unit that splits
its work as designed always runs a little over it (on a cold bake two thirds of
the bake's units ran 2.0 to 2.25 ms).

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
priority times the residency's display weight (`SdfMeshPathBake.Weight`).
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

Left for the bake: the actions still one unit each, measured above or below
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
`WorkBudget` carries no cancellation. The clean figures are owed by the Steam
Machine.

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

The presentation's consumers share one owner per kind on a pool
(`WorldClientJobs`), and a consumer's channel lives while it has jobs in
flight.

**Forks.** The mesh audit's loops, the map's scatter cells and a tool's ground
(`WorldGroundHeights.Derive`) fork through `PoolFork`; a relieved creation's
source tiles fork on the pool the emitting frame hands, at `Frame`, or on the
pool whose worker emits.

Left for the presentation: a far product's store read, a camera's open and its
graph's teardown stay on the runtime's pool, as I/O; the `world.map` verb
draws on a thread of its own, as a verb-driven tool; units still past 2 ms (a
far product's build, a minimap tile, a query field's emission); and a job does not run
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
  thread. Each owner names its pool: the pass-pipeline cache's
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

Left for the host and runtime: a compile's own asynchronous core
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
holds every runtime project to it (the projects `PuckHotPathRule` holds) but
the holdouts `PuckSchedulerHoldouts` lists; the tools and the test assemblies
are not held. What stands beside the pool names its reason:
- *I/O* (`OffPoolReason.Io`): a far product's store read, a camera's open and
  teardown, the adapter telemetry's open, the iteration clock's line, the mesh
  store's directory listing (`SdfMeshStore.EntrySetOf`), the shader core
  broker's answer reader, the authority store's checkpoint retirement, the
  extension host's worker, connections, embeddings and observations, the
  issuance exchange, the peer host's listener and accept loop, the remote
  authority's observations, acknowledgements and intent pump, the reload
  door's explanation, and a World's boot-time code identities and early device
  bring-up, which start before the host composes its pool.
- *A dedicated thread* (`DedicatedThread`): the audio render thread, the code
  warmer, the fence watch, the GPU memory provisioner, the stack lane, and the
  machine tape's image and digest captures (`WorldMachineTape.Start`, `Seal`),
  which wait on the machines' own threads and then encode or hash on the
  runtime's pool.
- *A tool* (`Tool`): `WorldDiagnostics`' reports and coincidence scan, each
  evaluated within its answer's deadline (the witness reads fork on the pool),
  `host.memory`'s walk, `world.map`'s drawing, a frame capture's encoder, and
  the irradiance volume's receiver readback for the probe verbs
  (`SdfMeshIrradiance.CpuQueryReady`).
- *A reading of the machine* (`MachineReading`): `ForeignLoad`,
  `ReadingProvenance.ThisMachine` and the benchmark report's processor count.

The holdouts are `Puck.Azure`, `Puck.Azure.Functions`, `Puck.Input`,
`Puck.Launcher`, `Puck.Machines`, `Puck.Networking`, `Puck.Platform`,
`Puck.Platform.Linux`, `Puck.Platform.Windows`, `Puck.Recording`,
`Puck.World.AgentHarness`, `Puck.World.Schema`, `Puck.World.Silo` and
`Puck.World.Transpiler`: 43 sites, most of them I/O loops and dedicated threads
to name, and two CPU work to move (`WorldSiloHost`'s checkpoint encode and
`WorldProjectionFeed`'s detached projection). A holdout leaves the list once it
builds clean with the rule (`-p:PuckSchedulerRule=true
-p:TreatWarningsAsErrors=false` lists its sites).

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
seen, and it is no build gate: that is a semantic rule in `Puck.Analyzers` (a
lock held across a member WAIT001 holds, the order of locks taken through
calls), not yet built.

## The parallel tick's contract

The rules every partitioned phase (T2 to T4) is checked against:

1. **Fixed partitions independent of the worker count**: contiguous ranges of
   a document-sized index space (bodies by entity index, 32 per partition;
   seats for the crossing scan, 32; snapshot rows, 256). Which thread runs a
   partition is dynamic; which elements it holds is fixed.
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
4. **A stable commit order that is today's execution order**: the join merges
   partition logs by (loop, entity index), simulated bodies before local seats,
   as `WorldPopulation.AdvanceSimulated` and `AdvanceSeats` run today.
5. **A fixed order for slot allocation, key minting and draw order.** Pool
   claims and key minting run only in serial phases; draw order is positional.
6. **Snapshots only at publication boundaries**: `EmitSnapshot` runs once at the
   step's end, after every join.

Kit bodies whose step is local already advance in fixed partitions
(`WorldBody.StepIsLocal`, `WorldPopulation.Partitions.cs`, which holds the
invariant); a kit body whose step writes state stays serial, and partitioning
it is a State and Server redesign (a journal per partition, foreign effects as
proposals applied at the join, the selector barrier at the join) with its own
review. Rule evaluation stays serial. Proof is by `puck test --reproduce` and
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

## Defects beside the build

The garbage cuts and the replay burst's tick budget run beside the steps as
ordinary work.

- [medium] On Vulkan under lockstep the control gap's tail during a lighting
  convergence is simulation and produce work, where D3D12 reads `simulate` at
  zero (`FixedStepPump.TryStep`, `FixedStepPump.Hold`; inferred from code).
  Name the work with `host.frames` on the tick lane and a `dotnet-trace` of a
  stepping iteration.
- [medium] Rated items' phases are not balanced (`PresentationPhases`): a long
  frame can land two items half a period apart on one frame, and nothing
  weighs a view's cost against a screen's. A phase on the shared presentation
  clock restores the spread but changes what `PresentationRate.Holds`
  promises: decide that first. Placement by cost belongs in J1's frame plan.
- [high] Concurrency was hand-rolled across the engine (`lock`, `Task.Run`,
  `new Thread`, `ThreadPool`, `Parallel.For`); SCHED001 now refuses CPU work
  beside the pool in every runtime project but the holdouts, whose 43 sites
  are still unnamed ([the analyzers](#the-analyzers)), and the lock sweep names
  each lock held across a wait and each nested lock. Left: clear the holdouts;
  a semantic lock rule as the build gate (a lock held across a wait reached
  through a call, a lock order across calls), since the sweep is syntactic;
  make thread ownership of the state arena, the frame thread and each GPU queue
  a checked type; prefer publish-once hand-off to shared state under locks;
  and research a schedule explorer (Microsoft Coyote) beside the `--workers`
  harness.
- [low] Beside the pool still, by name: the machine tape's captures wait on
  the machines' threads from the runtime's pool and encode or hash there
  (`WorldMachineTape`), where an asynchronous capture would let the encode be a
  pool job; and a World's boot-time code identities run on the runtime's pool
  because they start before the host composes its pool.
- [medium · unconfirmed] A tick-cadence screen source asked for at the tick's
  own rate has a new image only on a step's frame, so it would upload beside
  every tick (`RenderGraphScheduler`'s `SourceDue`). Read it with the
  scheduler's phase law at 30 Hz, then decide whether it uploads on the frame
  after the step.
- [low] `WorldViewPaneMappingLawTests.APortalFaceNoConsumerSeesSchedulesNothingUnlessItsWorldArrives`
  fails its arriving case: a session whose world's meshes still arrive behind
  the camera is not scheduled. Owner: rendering.
- [low] `WorldTestBatch.CompleteLeg` replays a whole leg as one pump operation
  and holds the worker's pump for it. Each replayed tick passes its own
  synchronous door (`WorldServer.Advance`), which the pump allowance never
  clips, so the replay freezes no tick early, but the leg's exit timer
  (`ExitAfterSeconds`) still runs during it.
- [high] Managed allocation churn: gen-1 collections dominate the slow frames
  (gen-1 pauses of 20 ms and more), and zero steady gen0 is not reached.
  Attribute allocation by thread (`dotnet-trace --profile gc-verbose` on a
  windowed World in motion, beside `host.frames`' `frameThreadAllocatedBytes`)
  and cut it at its sources, in measured order:
  - steady frame: `CacheRetention.EnforceSetsCore` enumerates the store on every write;
    smaller, `BindingBarSeatComposer.PlacedSlots` and
    `WorldMachineHost.State`'s strings;
  - cold bake: stage outputs not backed by native `Products`
    (`SdfContour.SplitAtCreases`, `SdfMeshMaterialCut.Build`,
    `SdfDualContouring.ExtractRefined`) and `Merge`'s bookkeeping; a
    stage's `RentedScope` tables are native storage. Read the `done` line's
    `allocated:` on the next cold bake;
  - young collections: fewer young objects referenced from old containers
    (`StateCell`, `WorldStateRow`, `UpsertStateRow`, the state journal).

  Continue with owned storage through `IAllocator` and `MimallocAllocator`.
- [low] Open from the allocation cuts: `SdfCompositionFrameSource` keeps the
  last emission's objects alive into gen2; `WorldRigidAssets` matches a
  template only on total material count, so one avatar joining invalidates
  every template, and its `TemplateScratch` is a second cache beside
  `WorldPlacementStamper`'s; `WorldSeatBindings` checks overlay gates in three
  places with two change detectors for one fact; `WorldSessionSceneEmitter`
  and `WorldAdjacencySceneEmitter` still allocate avatar material arrays.
- [high] Kit bodies' advance stays serial and is most of a creature crowd's
  tick, so the per-partition kit transaction, not the rigid step (T2), carries
  the parallel tick's main gain. A kit advance is one arena transaction on
  the one journal (`BeginKitStep`; foreign effects and selector commits in
  `WorldInputRuntime.Effects.cs`). A State and Server design with its own
  cross-family review, after T1 to T3 measure what stays serial. A town's
  inhabitants are kit bodies.
- [high] Rule admission is priced in time (`WorldRuleTimePricing`) from each
  device's figures in `worlds/standard/quality.puck`; the Steam Deck borrows
  the 2060's until measured (`puck bench rules --device steamdeck`). Left
  unpriced: the rule part's fixed per-tick host work
  (`WorldRuleHost.EvaluateWorldRules`); host effects that charge a door
  without counting it (`WorldIdentityFactEffect`,
  `WorldPlacementEffectCost.DocumentCost`); the host unit
  (`WorldRuleSpent.HostUnits`, priced at the check figure until
  `RuleCalibrationBench` gains a host leg); and the search lane
  (`SearchCapacity.MaxWorkUnitsPerStep`).
- [medium] Rule programs evaluate as closure trees (`ProgramClosures`). Left:
  common-subexpression elimination of pure reads within a rule (needs a
  structural operand identity); one version snapshot per sweep
  (`RuleEvaluator.VersionsMatch`); order-free folds (`all`, `any`, `count`)
  in vector lanes; binding-invariant gates decided once per sweep. A tree
  deeper than `ProgramClosures.MaxDepth` answers `Domain`; lower it without
  recursion if an author ever needs one.
- [medium] Snapshot emission's entity rows are a small share of its cost:
  profile the serial tail and `DeliverSnapshot` before T3 or R1 assumes
  otherwise.
- [medium] A held body's motion no pack has posed yet is outside its bound,
  and a held body shows its held pose for the one frame the rate views lag a
  camera cut (`PresentationRate.Holds`, `MotionReach`).
- [medium] Publication readers retry in a loop where one atomic step would do
  (`LatestSlotPublication.TryAcquireLatest`, `SingleSlotPublication`): move the
  rings' acquire onto `PublishBuffer<T>`'s index mechanism, keeping slot counts
  and GPU lifetime checks, as `SdfMeshIrradianceScene.Acquire`'s claim word
  already is. Needs a camera or probe-kernel run.

## Memory ownership

The plan designs memory ownership with scheduling; the account is described
in the [dotnet-performance reference](../../.claude/skills/dotnet-performance/SKILL.md).
Next: the CPU frame's item 3 and the owned
storage in [streaming and memory](streaming-and-memory.md#defects-beside-the-build),
then the bake stages whose arrays no owner claims.

- [medium] Managed working memory per admitted bake group is not all in its
  peak, so the account cannot pace the collections it causes: the planar
  merge's, collapse's and chunks' per-place tables are charged but managed,
  and stage outputs are arrays no owner claims.
- The job system's image check is a tolerant still comparison: build a verb,
  or a capture option, comparing two stills against a noise floor measured
  from repeat captures and reporting the regions beyond it, reusing the
  tick-exact motion comparison's tolerance
  ([procedure](../../.claude/skills/world-operator/references/captures-and-scripts.md#tick-exact-debug-capture)).

## Open questions

1. Calibrated unit bound (~2 ms), cap hysteresis window (60 frames), margin (1 ms), and which bake actions exceed the unit bound (J1).
2. Whether sliced GI convergence matches full-retrace stills within capture noise on GPU trace (C0.3/B1).

---

[Engine manual](../README.md)
