# The engine job system

What the job system is and how each subsystem runs on it is in [the job system reference](../reference/jobs.md). This plan holds what remains: the readings and calibrations owed, the work left to build, and the defects beside it.

## Frame-thread measurements

Read on the Steam Machine (RADV, Vulkan, 12 processors, `gallery-quick` paced):
- Produce runs 6.2–11.4 ms an iteration by chapter, led by capture, record and pump; the tick's parts are led by rules (0.5–0.7 ms), then delivery and machines.
- Every capture and prepare during produce has cause `host`, one an iteration; no freshness, scheduled, owed-upload or consumer-minimum capture runs.
- Gen0 and gen1 collections ran at about 450 each in 80 s before the job workers' allocation cuts, gen1 suspensions averaging 8.5 ms with a p99 of 41 ms.
- One more nested view costs about 0.27 ms of produce.
- The gallery route's lifts step in 45–90 ms (delivery and publish lead each step), with no in-chapter step past 100 ms; the produce parts sum to 93.5–95.5% of `produce-work` less its GPU waits.
- No tick-meets-burst iteration exceeds 16.7 ms standing at the debug world's `forecourt` and `gallery-arcade`.

Read on the RTX 4070 (`puck benchmark --headless --route gallery`, 17,567 iterations, quiet machine):
- The step costs 0.90–1.12 ms an iteration by chapter, led by rules (0.33–0.40 ms), then motion, responses and delivery; motion is 0.13–0.29 ms.
- No step reaches hundreds of milliseconds. The longest is 127 ms in "painting galleries and terrace", led by `TickPublish` (121 ms, with `TickResponses` 58 and `TickDelivery` 35 inside it); four more are 41–68 ms, each beside a gen0 and gen1 collection.
- Collections still pause 30–37 ms in three chapters. From "toybox and barrier glass" on, responses, publish and delivery allocate 10–53 KB an iteration each (the process 51–138 KB), where the first chapter's process allocates 6 KB.

## Readings and calibration owed

1. **The RTX 4070 under D3D12, windowed.** Produce parts within 5% of `produce-work` with GPU waits separate on the gallery route; `world.rates` `burst` and `host.frames` standing at `forecourt` and `gallery-arcade` under 16.7 ms; and the route's 30–37 ms collections gone once the responses' and publication's allocation is cut (Left to build, allocation).
2. **The Steam Machine again, at the final commit.** A cold bake's `bake-work` over-bound share and longest unit and its `done` line's allocation and pauses, gallery-quick's collections and pauses after the allocation cuts, and `puck bench world`.
3. **Calibrate** by measurement:
   - the wait budgets: `DirectXSurfaceCompositor.FrameLatencyWaitBudget`, Vulkan's `PresentWaitBudget` and `ReplacementWait`, `HostWaits.SlicedWakeLatency`, `GpuTeardown.Deadline`, `DeviceLossRecovery.ReacquireBackoff` and `ReacquireBudget`;
   - the pool's constants: the unit bound (2 ms) and its over-bound grace (`JobPool.UnitGraceMilliseconds`, 0.5 ms), the frame cap's hysteresis window (60 frames) and margin (1 ms), `JobPool.AwaitedShare` and `ShareLeadUnits`, and the workers' operating-system priority (`HostThreadClass.Forked`);
   - the bake's resumable work: its check intervals and chunk sizes.
4. **Checks.**
   - Waits: an armed `gpu.faults` device loss recovers across iterations with the console responsive; a minimized or occluded window keeps the control gap within the wait budget plus the pacer period; a teardown past its deadline prints no device-after-dispose errors.
   - The pool: a cold bake's thread count is the workers plus three plus the dedicated I/O, audio and machine threads; `quit` mid-bake exits cleanly on both backends; the first visible group bakes before unseen ones.
   - The parallel tick: a 40-seat fixture straddling a boundary matches its crossing log across worker counts; a 200-rigid-body and kit-producer fixture matches hashes across `--workers` counts with 0 B median tick allocation; a multi-row silo fixture matches serial per-tick hashes across worker counts, and its master step tracks its longest row.
   - Native state storage: `puck bench world` unregressed, and a rule text-cell overwrite then `world.undo` restores the exact text.
   - GI: windowed wall-removal and draw-move stills against a full retrace, within capture noise.
   - The seat driver's body scale, which reads the client's own mirror: gallery-quick's chapter hashes against the commit before it.
5. **One more stepped world's marginal cost**, once a live multi-world composition exists to read it on.

## Left to build

1. **Allocation.** A fresh build's rule compilation still allocates about 3.1 GiB beneath `RuleCompiler.CompilePlaced` (`CompileInstructions`, `FoldConstants`, the bodies `ShortCircuit` interns) and 0.5 GiB beneath `RuleDataflow.WalkExpression`; an epoch-moving tick still walks every rule's dataflow and binds its sweep sets again before it keeps its schedules; the shading edit normalizes and serializes its new row once for `WorldPrototype.DiffersInShadingAlone`'s shading-free digest and copies every shape it normalizes; a portal screen's session mirror installs a whole `WorldStateMirror` of its destination at its first follow (`WorldSessionSceneEmitter.ResolveCamera`); the relight's batch input rows double to a drain's size once per volume (`SdfMeshIrradiance.BeginRelightGpu`); and the gallery route's first chapter showed a 29 ms pause beside an induced gen2, likely `MemoryAccount`'s authoring reclaim on a machine short of free memory. On the 4070's headless gallery route, responses, publish and delivery allocate 10–53 KB an iteration each from its second chapter on, beside its 30–37 ms collections and its 127 ms publish step.
2. **The subsystems' known limits**, listed with each in the reference: [the bake](../reference/jobs.md#the-bake-on-the-pool) (its actions still one unit each, the finished mesh's store write, the locks below it), [the presentation](../reference/jobs.md#the-presentation-on-the-pool) and [the host and runtime](../reference/jobs.md#the-host-and-runtime-on-the-pool).
3. **Kit bodies' advance** stays serial and is most of a creature crowd's tick, so the per-partition kit transaction, not the rigid step, carries the parallel tick's main gain. A kit advance is one arena transaction on the one journal (`BeginKitStep`; foreign effects and selector commits in `WorldInputRuntime.Effects.cs`). A State and Server design with its own cross-family review, after the tick breakdown measures what stays serial; rank the crossing scan's partitions against the serial tick cuts by the same breakdown.
4. **Compiled motion.** A rig's drivers resolve what their signals read once, as it compiles (`CreationRigDriver.Kind`), so a frame dispatches on a kind rather than comparing names. The body step still interprets `CompiledBodyMotionProgram`'s phased ops per body per step; motion is 0.13–0.29 ms of the gallery route's step on the 4070, so a compiled evaluator (and a GPU transform kernel with program-derived bounds) waits for the kit breakdown to show its dispatch cost on a creature crowd.

## Defects beside the build

The concurrency design's cross-family review (Codex, read-only) left these; what it found and the pool now answers (the fair share's lead read as zero, a settlement returning before its last handoff, a late await's step on a disposed pool, an admission's job run twice, a pre-cancelled `TaskJob` running, a cancelled build's unit callbacks unwaited, run-after edges across pools, the alone admissions' count) has laws in `JobPoolLawTests`.
- [high · conditional] A pool unit that waits for an asynchronous build (`BackgroundBuild.WaitFinished`) runs only its synchronous start; its continuation needs a worker, so with every worker so held it never runs. `BackgroundJob.RunUnit` forbids waiting on another job, and nothing enforces it; no production caller was shown to do it.
- [high · unconfirmed] A live host admits a document asynchronously (`waitsForAdmissions: false`), so a transfer to a destination not yet running can find its row started before or after a tick's drain by the admission's wall-clock end (`WorldDocumentAdmissions`, `WorldInstanceHost.Transfers`). Scenario hosts wait. Read whether a live host's recording replays the start at the same master tick; if not, hold the boundary for the admission or record the activation tick as an authority input.
- [medium] A full `JobChannel` parks settled jobs without bound (`m_parked`): a capacity-1 channel no one reads holds every result submitted to it. Give a channel outstanding-result credits at submission.
- [medium] A worker joining its own nested `Tick` fork, or a `Lighting` fork, takes no higher class's work between partitions, and a slot-exhausted fork runs inline with no class check; `Inherited` also lets a `Frame` partition open a `Tick` fork (`IForkPool`). Check the higher classes at partition boundaries, or narrow the stated order.
- [low] A peers' order that names no first excludes its whole group only when the class has no other candidate (`JobPeers`): an independent owner's runnable job suppresses the fallback. Resolve each group from one snapshot per selection.

- [medium] On Vulkan under lockstep the control gap's tail during a lighting
  convergence is simulation and produce work, where D3D12 reads `simulate` at
  zero (`FixedStepPump.TryStep`, `FixedStepPump.Hold`; inferred from code).
  Name the work with `host.frames` on the tick lane and a `dotnet-trace` of a
  stepping iteration.
- [medium] Rated items' phases are not balanced (`PresentationPhases`): a long
  frame can land two items half a period apart on one frame, and nothing
  weighs a view's cost against a screen's. A phase on the shared presentation
  clock restores the spread but changes what `PresentationRate.Holds`
  promises: decide that first. Placement by cost belongs in the pool's frame plan.
- [medium] Make thread ownership of the state arena, the frame thread and each
  GPU queue a checked type; prefer publish-once hand-off to shared state under
  locks; and research a schedule explorer (Microsoft Coyote) beside the
  `--workers` harness.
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
  profile the serial tail and `DeliverSnapshot` before the crossing scan's
  partitions or replication assume otherwise.
- [medium] A held body's motion no pack has posed yet is outside its bound,
  and a held body shows its held pose for the one frame the rate views lag a
  camera cut (`PresentationRate.Holds`, `MotionReach`).
- [medium] Publication readers retry in a loop where one atomic step would do
  (`LatestSlotPublication.TryAcquireLatest`, `SingleSlotPublication`): move the
  rings' acquire onto `PublishBuffer<T>`'s index mechanism, keeping slot counts
  and GPU lifetime checks, as `SdfMeshIrradianceScene.Acquire`'s claim word
  already is. Needs a camera or probe-kernel run.

## Memory ownership

Memory ownership is designed with scheduling; the account is described in the
[dotnet-performance reference](../../.claude/skills/dotnet-performance/SKILL.md).
Next: the CPU frame's item 3 and the owned storage in
[streaming and memory](streaming-and-memory.md#defects-beside-the-build), then
the bake stages whose arrays no owner claims.

- [medium] Managed working memory per admitted bake group is not all in its
  peak, so the account cannot pace the collections it causes: the planar
  merge's, collapse's and chunks' per-place tables are charged but managed,
  and stage outputs are arrays no owner claims.
- The image check is a tolerant still comparison: build a verb, or a capture
  option, comparing two stills against a noise floor measured from repeat
  captures and reporting the regions beyond it, reusing the tick-exact motion
  comparison's tolerance
  ([procedure](../../.claude/skills/world-operator/references/captures-and-scripts.md#tick-exact-debug-capture)).

---

[Engine manual](../README.md) · [The job system](../reference/jobs.md)
