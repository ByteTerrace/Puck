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
