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
- Each lift step allocates 15.5 MB (the RTX 2060 reads 15.5–17.4 MB and its longest step 171 ms beside a 37 ms pause). `puck host allocations` over the route names it: a lift's step installs a definition, and each install recompiled the whole presentation manifest, its instance paints read and their texts parsed again at every instance (`WorldPresentationManifest.Compile`, about 300 MiB of the route's 940); rebuilt the collider set for the responses (`WorldColliderSet.Build`, 70 MiB) and the responders' index (`WorldTick.IndexResponders`, 25 MiB); and a moving net row allocated its colliders afresh every tick (`WorldColliderSet.RecordNetColliders`).

Read on the Steam Machine before the fair share's fix:
- A cold bake of the official world takes 395 s; `bake-work` runs 344,765 units, 6.9% over bound (85% before the bake's bound), the longest 3.0 s; the `done` line allocates 2.72 GB (31.4 before) with 1.18 s of pauses (17.8). The near groups land half at 168.5 s, against 68.2 s before.
- gallery-quick pauses no collection 20 ms or more (12 before); allocation runs 60–762 KB an iteration by chapter.
- `puck bench world`: idle tick 0.41 ms, paced tick 1.46 ms, quiet-tick allocation 0 B, the shading edit's tick 33 ms allocating 13.1 MB.
- `quit` and a window close mid-bake exit in 0.6 s; three `gpu.faults` losses each recover in one attempt in 2.3–2.4 s with the console answering; a minimized or off-screen window's control gap stays under 23 ms.

Read on the RTX 2060 (D3D12, 6 processors, 3 workers) before the fair share's fix:
- The headless gallery's lifts: one step of 171 ms (publish 161, delivery 109) beside a 37 ms pause, 13 pauses of 20 ms or more.
- Windowed gallery-quick: produce parts sum to produce less its GPU waits exactly; produce 5.4–11.3 ms by chapter, the tick 2.0–3.6 ms led by rules; no collection pauses 20 ms (gen1 at most 12.5 ms).
- A cold bake takes 733 s, its near groups all landed by 214 s; 8.8% of its units over bound, the longest 3.5 s; `quit` 60 s into it exits 0 in 1.2 s.
- The pacer's wait p99 28 ms and the device-blocked wait at most 5.8 ms; the control gap at most 38.9 ms minimized and 50.1 ms occluded; four losses each recovered in one attempt in 4.2–8.7 s.

## Readings and calibration owed

1. **The RTX 4070 under D3D12, windowed (2560×1440, its frame bar)** — read. gallery-quick's produce parts sum to within 1% of `produce-work` in every chapter, and no collection pauses 20 ms (the longest 18.8 ms, 20 collections in 3,186 iterations); the route is GPU-bound there (its passes take 16.5–21 ms a frame, so p95 is 33 ms), which is rendering's to answer. Standing at the debug world's `forecourt` the frame holds 16.67 ms (p99 16.77, none past 18.4 ms, bursts 0) with produce at 2.3 ms; at `gallery-arcade` while the moon's routed residency still baked, p99 25 ms and one 171 ms frame (the defect below).
2. **The share's calibration** — read on the Steam Machine. `JobPool.AwaitedShare` 4 and `ShareLeadUnits` 8 stand: two cold bakes of the official world land their near groups half / nine tenths / all at 50–54 / 61–68 / 178–180 s and agree on their totals within 2 s (438–440 s of baking); `ShareLeadUnits` 32 swung its nine tenths from 76 to 156 s and baked 465–502 s; `AwaitedShare` 8 landed nine tenths at 66 s and baked 434 s; a zero lead (the share broken) landed 168 / 194 / 224 s and baked 395 s. The share buys the near groups two minutes for about 10% of the total, the awaited work interleaving with the backlog. A cold bake can restart its residency's bake mid-way (a new program, promotion or rung starts new accounts), which its start line names.
3. **Calibrate** by measurement. The wait budgets the readings reach stand, each far above what it bounds: `DirectXSurfaceCompositor.FrameLatencyWaitBudget` (100 ms) over a 4070 frame whose worst standing interval is 17.2 ms and a 2060 whose device-blocked wait is at most 5.8 ms; Vulkan's `PresentWaitBudget` (50 ms) over the Steam Machine's presents (p99 0.41 ms, at most 2.2 ms); `GpuTeardown.Deadline` (10 s) over a `quit` gone in 0.6–1.7 s on all three machines. `DeviceLossRecovery.ReacquireBudget` is 30 s, over three times the slowest recovery (8.7 s on the 2060, where 10 s left 1.3 s to spare). Owed:
   - the waits no reading exposes as a distribution: Vulkan's `ReplacementWait` (100 ms, its acquire and fence), `HostWaits.SlicedWakeLatency` (1 ms), and `ReacquireBackoff` (250 ms), which no loss has exercised, each recovering on its first attempt;
   - the pool's constants: the unit bound (2 ms) and its over-bound grace (`JobPool.UnitGraceMilliseconds`, 0.5 ms), once the bake's actions that still run as one unit each are split (a cold bake's units are 7–9% over bound, the longest 3.2 s, its done line's `over-bound-steps` naming them), the frame cap's hysteresis window (60 frames) and margin (1 ms), which no reading exposes rising and falling, and the workers' operating-system priority (`HostThreadClass.Forked`);
   - the bake's resumable work: its check intervals and chunk sizes, with those actions split.
4. **Checks.** Read on the Steam Machine at perf-6: device loss, a minimized or off-screen window, `quit` mid-bake on Vulkan, and `puck bench world`; on the 4070, `quit` two minutes into a cold bake on D3D12 exits 0 with no device-after-dispose line. Held by laws: two hundred rigid balls, and two hundred kit bodies running their producers, step to the same state hash every tick with no pool and at two and four workers, the pooled runs forking (`ParallelTickDeterminismLawTests`); a text cell's overwrite undoes to its exact earlier text, slot or keyed (`UndoRedoLawTests`). Still owed:
   - Waits: a teardown past its deadline prints no device-after-dispose errors.
   - The pool: the first visible group bakes before unseen ones.
   - The parallel tick: a 40-seat fixture straddling a boundary matches its crossing log across worker counts; the two hundred bodies' median tick allocation 0 B; a multi-row silo fixture matches serial per-tick hashes across worker counts, and its master step tracks its longest row.
   - GI: windowed wall-removal and draw-move stills against a full retrace, within capture noise.
   - The seat driver's body scale, which reads the client's own mirror: gallery-quick's chapter hashes against the commit before it.
5. **One more stepped world's marginal cost**, once a live multi-world composition exists to read it on.

## Left to build

1. **Allocation.** A fresh build's rule compilation still allocates about 3.1 GiB beneath `RuleCompiler.CompilePlaced` (`CompileInstructions`, `FoldConstants`, the bodies `ShortCircuit` interns) and 0.5 GiB beneath `RuleDataflow.WalkExpression`; an epoch-moving tick still walks every rule's dataflow and binds its sweep sets again before it keeps its schedules; the shading edit normalizes and serializes its new row once for `WorldPrototype.DiffersInShadingAlone`'s shading-free digest and copies every shape it normalizes; a portal screen's session mirror installs a whole `WorldStateMirror` of its destination at its first follow (`WorldSessionSceneEmitter.ResolveCamera`); the relight's batch input rows double to a drain's size once per volume (`SdfMeshIrradiance.BeginRelightGpu`); and the gallery route's first chapter showed a 29 ms pause beside an induced gen2, likely `MemoryAccount`'s authoring reclaim on a machine short of free memory. A lift's step installs a definition, and each install still builds a whole collider set (`WorldColliderSet.Build`, whose posed rows and net scratch start empty) and the presentation manifest's binding sets afresh (`WorldPresentationManifest.Builder`): on the 4070's headless gallery route a lift step allocates 10–12 MB, where it allocated 15.5 MB before the manifest replayed its instance paints and the responders kept theirs, and one pause reaches 20 ms (33 ms; fifteen did), the worst step 63 ms (127). Make both incremental over the rows an install moved.
2. **The subsystems' known limits**, listed with each in the reference: [the bake](../reference/jobs.md#the-bake-on-the-pool) (the actions still one unit each, which its done line's `over-bound-steps` names: the refinement's plan to 3.1 s, the split to 2.5 s, the surface's choice to 1.3 s; and the resumable work whose resume points lie too far apart, which `over-bound-most` names: the refined contour's extraction in about 12,000 units to 46 ms, below its one phase label's reach, `SdfLatticeSteps`, `BoundsDescent` and `CompleteFrom`'s continuation; the finished mesh's store write; the locks below it), [the presentation](../reference/jobs.md#the-presentation-on-the-pool) and [the host and runtime](../reference/jobs.md#the-host-and-runtime-on-the-pool).
3. **Kit bodies' transactional advance.** A kit body whose step is local advances in fixed partitions, held to one state at any worker count (`ParallelTickDeterminismLawTests`); one whose step writes state stays serial, since a kit advance is one arena transaction on the one journal (`BeginKitStep`; foreign effects and selector commits in `WorldInputRuntime.Effects.cs`), and partitioning it is a State and Server design with its own cross-family review. The breakdown does not yet ask for it: on the 4070's gallery route every body's step together (`TickMotion`, kit and rigid) is 0.13–0.29 ms of a 0.9–1.1 ms step, rules lead, and no world in the repository holds a creature crowd whose transactional kit steps would lead. Design it when one does, ranking the crossing scan's partitions against the serial tick's cuts by that world's breakdown.
4. **Compiled motion.** A rig's drivers resolve what their signals read once, as it compiles (`CreationRigDriver.Kind`), so a frame dispatches on a kind rather than comparing names. The body step still interprets `CompiledBodyMotionProgram`'s phased ops per body per step; motion is 0.13–0.29 ms of the gallery route's step on the 4070, so a compiled evaluator (and a GPU transform kernel with program-derived bounds) waits for the kit breakdown to show its dispatch cost on a creature crowd.

## Defects beside the build

The concurrency design's cross-family review (Codex, read-only) left these; what it found and the pool now answers (the fair share's lead read as zero, a settlement returning before its last handoff, a late await's step on a disposed pool, an admission's job run twice, a pre-cancelled `TaskJob` running, a cancelled build's unit callbacks unwaited, run-after edges across pools, the alone admissions' count, a leaderless peers' group starved beside another owner) has laws in `JobPoolLawTests`. A worker joining a fork of its own, or running one inline, now takes the partitions of every class above it between its own, and a fork opened in pool work always takes that work's class (`IForkPool`); no law discriminates the join's preemption, which needs a worker held in a nested join while another class opens a fork, so it rests on the fork laws and the server, presentation and silo suites. A live World's admission resolving at a later boundary than a scenario's is by design (`WorldInstanceHost`'s `waitsForAdmissions`), and a row's replay re-lands its arrivals from its own tape (`WorldReplayEntry.Arrival`), whatever boundary its start found.
- [high · conditional] A pool unit that waits for an asynchronous build (`BackgroundBuild.WaitFinished`) runs only its synchronous start; its continuation needs a worker, so with every worker so held it never runs. `BackgroundJob.RunUnit` forbids waiting on another job, and nothing enforces it; no production caller was shown to do it.
- [medium] A full `JobChannel` parks settled jobs without bound (`m_parked`): a capacity-1 channel no one reads holds every result submitted to it. Give a channel outstanding-result credits at submission.
- [medium] An undo that installs whole re-derives the rows rules write as a load does, so an operator's write to such a row undoes to the rule's value; an undo that installs values (the state alone moved) keeps the replay's value. On the official world, `world.undo` of an overwrite of `menuBody` (which the menu's rule sets from `menuLineTexts`) reads `''` after a whole install early in a run and the earlier text later in it, where a row no rule writes (`menuHintTexts`, on the 2060) undoes to its exact text through a whole install. Decide whether a whole install keeps the replay's values of rule-written rows.
- [high · seen once] The frame thread's wait serviced a bake's GPU take that ran 159 ms (`[sdf.gpu-work] long sdf.world taking a SdfMeshBakeGpuWork job 159.3ms on=Puck.Launcher Window Pump`), a 171 ms frame, about 18 s after the debug world's seat first arrived at `gallery-arcade` while the moon's routed residency baked (4070, D3D12). A take runs under the bake's gate (`SdfMeshPathBake.TakeUnderGate`), which it enters only when free, so the time is the take's own work; neither a repeat arrival nor a fresh boot's first arrival reproduced it, where takes cost 13 ms a minute in all. Catch it with `puck host samples --focus TakeUnderGate` across the moon's first bake.
- [medium · 2060] A minimized window composes its frame at its last extent and skips only the presenter, by design (`WindowHostPresentation`), so readiness, bakes and captures progress unseen; on the 4070 the timer paces it at about 50 Hz with 1.75 ms of produce and no step shed. On the 2060 the work rose instead: about 28 iterations a second at 23 ms of produce and simulate, its rules at 3.3 ms an iteration, shedding steps (696 to 832 in 20 s). Read `host.frames` minimized there to name what grew.
- [low] A cold boot prints 16 `[code identity] Unlisted hidden member folded into the identity` lines, for members of `FileLock`, `ConfinedDirectory`, `RentedArrays.Rent` and `ProcFile` reached from `CacheRetention` and `HostMemory`: list them where the identity's walk expects them, or give the walk their boundary.
- [low] `frames.csv`'s per-iteration `parts` column omits parts (its sums reach 91.5–96.2% of produce on the 2060), where `run.json`'s sums are whole.
- [low] A cold bake's process runs 60 machine threads (one a screen machine of the official world's 24 + 24 + 12) beside the pool's workers.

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
