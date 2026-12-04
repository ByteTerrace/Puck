# The engine job system

One scheduler for frame-critical work, the deterministic parallel tick, background bake and GI, and bounded waits. Built: the scheduling stage (`PresentationRate.Holds`, `PresentationPhases`), the wait door and `WAIT001` (`Puck.Abstractions`, C0.1–C0.5), `MemoryAccount`, native movers 1–2, worker-count harness (`--workers`), snapshot partitions (T1), GPU culling in indirect paths (R2), `JobPool` foreground classes (`Frame`/`Tick`) and `WorldCreationInstances.PackTransforms` fork, and the step thread (`WorldStepThread`, `HostLoop`, `WorldLinkBoundary`).

## Frame-thread measurements owed

Before tuning smaller costs, collect on the RTX 4070:
- Standing produce and tick splits (`HostFrameWorkPart`, `HostWorldWork`) on the benchmark route.
- Captures and prepares during produce counted by cause (scheduled render, owed upload, consumer minimum, freshness check in `RenderGraphRuntime.CollectUnchanged`).
- Per-iteration managed allocations and GC pauses by allocating thread and source on both backends (`gc-verbose`).
- Marginal CPU cost of +1 stepped world and +1 nested view on scratch worlds.

## Build order

1. **Lift slow steps and frame-thread breakdowns.** Fix the lift chapter's 0.6–0.8 s steps at their cause: make installed rigid-body contact probes and per-session state delivery on a door swap (`WorldSessionSink.DeliverState`, `WorldDeliveryCursor.FrameMoved`) follow only changed rows. Add the missing frame-thread measurements above. *Check:* `puck benchmark --headless --route debug --chapter "the lift"` shows no hundreds-of-ms step; produce parts sum within 5% of `produce-work` with GPU waits separate.
2. **Per-frame allocation cuts.** Eliminate per-iteration managed allocations on frame and background threads named by the `gc-verbose` trace (including on the 16 GB RTX 2060 during motion and cold bake). Lower `System.GC.ConserveMemory` only if LOH compaction dominates pauses; never switch GC mode to mask churn. *Check:* 20–28 ms GC pauses disappear on the benchmark route.
3. **S1 standing reading.** Read `world.rates` `burst` and `host.frames` standing at `debug.go desktop` and `debug.go overlook` to confirm no tick-meets-burst iteration exceeds 16.7 ms.
4. **C0.6–C0.8 bounded waits.**
   - **C0.6:** Route fence, device, present (`ISwapChainPacing.TryWaitForFrame`, `BeginFrame`, Vulkan present wait) and `DeviceLossRecovery` waits through the door; add native wait entry points (`WaitForSingleObject`, `vkWaitForFences`, `vkWaitForPresentKHR`, `vkQueueWaitIdle`, `vkDeviceWaitIdle`, `vkWaitSemaphores`) to `WAIT001`; fold `GpuFenceBlocking` into door accounting; implement three teardown outcomes (drained, device proven lost, unretired closure kept until process exit); calibrate wait budget and stall deadlines.
   - **C0.7:** Route `WorldServer.AttachSink` / `LoopbackTransport` primer attach through `WorldServer.ExecuteAuthorityOperation` and audit callback lock order.
   - **C0.8:** Classify live requests (`QueuedWorkerLifecycle.EnqueueAndWait`, `WasmModuleLoader.Load`, `BackgroundBuild`, `FrameCaptureRequest`), startup rendezvous, probe/compile/storage callers; enable `WAIT001` on all cleared projects.
   - *Check:* armed `gpu.faults` device loss recovers across iterations with console responsive; minimized/occluded window keeps control gap within wait budget + pacer period; teardown past deadline prints no device-after-dispose errors.
5. **J1 pool and channels.** Write a short concurrency design for cross-family review first, turning on the scheduler analyzer and `puck scan`'s `LockAnalyzer` per migrated project. Extend `JobPool` (`Puck.Hosting.Jobs`, `max(2, ProcessorCount - 3)` workers) with strict class order (`Frame` > `Tick` > `Bake` > `Lighting`), resumable bounded background units (~2 ms), run-after dependency edges, pump-owned pollable fork operations, hysteresis background cap while the frame thread works, per-owner bounded `System.Threading.Channels` completion channels, and clean shutdown settlement. Migrate `SdfMeshPathBake` (deleting its dedicated pool and fixing its GPU readback slot handoffs first), `SdfMeshIrradiance`, `SdfKernelTreeLoad`, `SdfCompositionFrameSource`, `BackgroundBuild`, `GpuImageLeases`, `WorldFramePresenter`, `WorldServer.Reflow`, `ShaderCompiler` (deleting `ShaderCompileTurns`), `NavigationRuntime`, and runtime `Parallel.For` sites. *Check:* cold bake thread count matches `workers + 3` plus dedicated I/O/audio/machine threads; `quit` mid-bake exits cleanly on both backends; first visible group bakes before unseen ones.
6. **T3 crossing scan partitions.** Partition seat crossing scan (32 seats/partition) with occupancy deltas; rank against serial tick cuts using the tick breakdown. *Check:* 40-seat fixture straddling boundary matches crossing log across worker counts.
7. **T2 rigid advance partitions.** Audit `WorldColliderSet`, `FixedStaticContactSolver` and `FixedFieldContactSolver` shared scratch first, then partition rigid body advance (32 bodies/partition) with partition-owned scratch. *Check:* 200-rigid-body + kit-producer fixture matches hashes across `--workers` counts with 0 B median tick allocation.
8. **T4 silo and multi-world rows as jobs.** Fork per-row `WorldInstanceHost.StepInstances` as `Tick` jobs after serial transfer drain (reading neighbours as of the previous collect via outbox), move remaining synchronous gate paths into the row mailbox, and stagger cadence checkpoints off-step (`WorldSiloHost.TryCaptureRow`). *Check:* multi-row silo fixture matches serial per-tick hashes across worker counts and master step tracks longest row.
9. **Serial tick and produce cuts.** Fix top tick bottlenecks (`BodySupportMemo.Query` / `SdfBoundsCache` misses for moving boxes; `WorldRuleHost.DeriveFacts` full scan, which [body-state-door](body-state-door.md) D9 closes) and produce bottlenecks (4-sample gradient in `SdfFieldEvaluator.TryFieldGradient`, redundant draw-record uploads in [visibility](visibility.md), compiled motion over interpreted motion).
10. **B1 GI CPU work as jobs.** Move irradiance scene build, placement and selection onto `Lighting` jobs under J1, deleting remaining `Parallel.For` sites; verify windowed wall-removal and draw-move stills against full retrace.
11. **M3 native movers 4 and 5.** Unmanaged scratch leases, split journal, numeric columns, and tick deliveries. *Check:* `puck bench world` unregressed; rule text-cell overwrite + `world.undo` restores exact text.
12. **Ordinary follow-ups (independent of J1):**
    - **Replay-burst hook barrier:** bound `WorldServerStepShell` / `WorldReplayTape.Drive` fast-forward bursts by `min(FastForwardBurst, nextBarrier - completedTick)` over `world.at`, wait gates, schedules and capture rows so hooks fire on their exact tick.
    - **Camera late-latch pipeline** (optional, once produce is fast): bind a tiny late-latch camera uniform buffer after GPU submission so mouse rotation after frame-prepare updates the submitted view without re-recording.
    - **HDR CPU capture delta-runs fallback:** if HDR capture copy cost shows up in benchmarks, pack changed scanline runs instead of full-frame copies.

## The scheduler

The design J1 builds. `JobPool` (`Puck.Hosting.Jobs`) is its foreground part
today: `JobWorkers.Count - 1` threads in `JobPool.WorkerClass`, ahead of
background work and behind the frame thread, forks by `JobClass` (`Frame`,
then `Tick`) with partition indices from each fork's own counter, one
completion and error policy (every partition runs, then the lowest-numbered
failing partition's exception is rethrown), and wake signals topped up rather
than added (`PendingWakes`). J1 grows this object into the rest; it adds no
second pool.

**One pool, sized from the machine.** `max(2, Environment.ProcessorCount - 3)`
workers (`JobWorkers.MachineWorkers`): every logical processor less the frame
thread, the simulation step's thread and the audio render thread; the Steam
Deck runs 5. Nothing else in the engine starts a CPU worker, so these move
onto it: the bake's own pool (`SdfMeshPathBake.Workers`, its work and answer
queues and its floor judge), the irradiance volume's workers and
`Parallel.For` sites (`SdfMeshIrradiance`, its placement and scene builds),
the other runtime `Parallel.For` sites (`SdfMeshChunks`, `SdfMeshCpuField`,
`SdfSampledLattice.PrimeSigns`), the thread-pool `Task.Run` sites below, and
every site that sizes work from `Environment.ProcessorCount` on its own
(`SdfMesh.Restore`, `GpuPassPipelineCache`'s `BuildConcurrency`,
`ShaderCompileTurns`, `ManagedFontAtlasGenerator`). Threads run at normal OS
priority; what protects the frame is the class order, the bounded unit, the
dependency rules and the cap.

**Classes, in strict order**, each ranked within by its owner's comparer (ties
by submission order): `Frame` (view recording, the residencies' packing and
upload recording, the pose pack, a lockstep frame's converging irradiance
drain), `Tick` (the parallel tick's partitions), `Bake` (the mesh bake's group
stages and lattice answers ranked live by `SdfMeshPathBake.RankOf`, kernel-tree
compiles, shader pipeline builds, the composition build, the presentation
query field) and `Lighting` (the irradiance volume's CPU work in its own
order, response preparation, the reflow preview). The scheduler takes the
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
outside the pool and enqueues the job when it completes. A `Frame` job never
waits on a background job: it reads the latest published result, and a
lockstep frame's GI runs as a `Frame` fork. A publisher whose result channel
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
moved: I/O, which completes into its owner's channel; verb-driven tools (the
capture encoder, diagnostics); and dedicated threads (audio render, input
loops, sockets, the hot-reload agent, the code warmer, the machine worker,
whose `QueuedWorkerLifecycle.Drain` should reuse one retained reset event
rather than allocate one per synchronous step).

**The scheduling stage is the first policy.** The frame plan
(`PresentationRate.Holds`, `SdfUpdateRateTiers.HeldHertz`,
`PresentationPhases`) says whether an iteration carries a tick, which rated
tier is due and which bodies pose; the `Frame` forks take their work from it,
and the scheduler re-decides no rate.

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
   thread ([per-job scratch](#per-job-and-per-partition-scratch)). Which of
   `WorldColliderSet`'s working lists a rigid body's step writes is T2's first
   task.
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

Built: `Puck.Abstractions.Memory.ScratchContext`. One context holds, for each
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

## Open questions

1. Whether rigid contact generation (`WorldBody.ProbeRigidSurface`) can partition ahead of `FixedRigidWorld` given shared attached collider state (T2).
2. Whether `FixedStaticContactSolver` / `FixedFieldContactSolver` hold working scratch beyond candidate lists (T2).
3. Calibrated unit bound (~2 ms), cap hysteresis window (60 frames), margin (1 ms), and which bake actions exceed the unit bound (J1).
4. Whether sliced GI convergence matches full-retrace stills within capture noise on GPU trace (C0.3/B1).

---

[Plans](README.md) · [Open items](open-items.md#engine-job-system)
