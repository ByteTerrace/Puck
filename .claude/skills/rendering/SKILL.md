---
name: rendering
description: "Maps Puck's SDF renderer, HLSL dispatches, SdfOp, mesh bake, shadows, probe lighting, GPU residency, shader reload, frame captures, and GPU cost on Direct3D 12 and Vulkan. Sculpting: sdf-authoring."
---

# Rendering

| Task | Start here |
|---|---|
| Change a field operation or its bounds | `SdfOp`, the catalogues and `SdfFieldFormulas` in SignedDistance. Trace the fixed-point reader through `SdfFieldEvaluator` and the GPU reader through `mapCore` in `field/sdf-map.hlsli`. |
| Change contouring, bake identity or mesh storage | `SdfMeshPathBake`, `SdfDualContouring`, `SdfMeshStore` and `SdfMeshRegionArena`. [Sampled fields](../../../docs/rendering/sdf/handbook/sampled-fields.md) |
| Trace a tier change, an unsettled bake or a memory wait | Follow the [bake decisions](../../../docs/plans/bake-memory.md#what-starts-a-bake-and-what-can-stop-one) from `SdfMeshTier.ViewTier` through `Ladder.Advance`. Compare the done line's exclusive `wall` intervals with `world.residency` and its oldest `waits`. |
| Change a frame pass or its resources | `SdfWorldPasses`, `SdfWorldPassRecorder`, `SdfWorldPipelines` and `Assets/Shaders/Sdf/passes` in `Puck.SdfVm`. [Frame rendering](../../../docs/rendering/sdf/handbook/frame-rendering.md) |
| Change instances, streaming or work admission | `WorldSceneEmitter` and `WorldPlacementStamper` in Client. Follow `SdfWorldTables`, `SdfWorldResidency`, `SdfMeshRegionStore` and `SdfGpuWork` on the GPU side. |
| Change a draw's record, its look entry or what a change of look reaches | `SdfMeshRecord` (both layouts), `SdfMeshDresser` (entries, stride, pages), `SdfMeshRows` (entries and their journal), `SdfWorldTables.MeshEntries.cs` (`StageChangedEntries`, `NoteRowLook`) and `frame/sdf-mesh-records.hlsli` (`sdfMeshLookWord`). [The decision](../../../docs/decisions/rendering.md#a-draw-record-names-a-look-entry) |
| Change what a scene emits into its program, or what a program change costs | `SdfCompositionFrameSource` composes; `SdfProgramSegments` holds each emitter's segments and their seats; `ISdfSceneEmitter.EmitSegments` names them (`WorldSceneEmitter`, `WorldCreationInstances.EmitSegments`); `SdfProgramChanges` on `SdfProgramDelta` tells a reader what a build changed. [Composing from segments](#composing-a-program-from-segments) |
| Change a render graph or authored shader | `RenderGraphRuntime` in Shaders and `SdfShadeProgram` in SignedDistance. [Runtime contracts](references/runtime-contracts.md) |
| Change irradiance, exposure or probes | `SdfMeshIrradiance`, `SdfMeshProbeTrace` and the views shaders. [Mesh irradiance](references/mesh-gi.md) |

## Changing the instruction set

Edit the catalogue and shared formula. Derive dispatch and layout from the C# definitions in `SdfIsaHlsl`, `SdfRenderHlsl` and `SdfKernelInterfaces`. Verify the generated declarations with `puck shaders generate --check`. Follow a shape through operand packing, the fixed-point evaluator, the GPU bake and conservative bounds. A marching optimization must preserve the step bound, and a rejected branch must preserve the winning distance and material. [Field correctness](../../../docs/rendering/sdf/reference/lipschitz-and-field-correctness.md)

## Composing a program from segments

A program is linked from retained segments, each emitted alone and kept until the revision its emitter names for it moves ([the decision](../../../docs/decisions/rendering.md#a-program-is-composed-from-segments-that-keep-their-seats)). When you change an emitter or anything that reads a program by number:

- An emitter's segment revision covers everything that segment's emission reads. A segment that reads something its revision leaves out draws stale content with no error. `WorldSceneEmitter.EmitSegments` sorts its revision components by which segments read them; a new component is read by every segment until you place it.
- An emission may run twice in one pass (a segment that outgrew its seat is emitted again at the top) and may run with nothing changed (a settling segment), so it records beside the program only what it can record again.
- A segment emits absolute instance ordinals, material ids and dynamic slots. Never store a number relative to the builder's start; ask the builder (`InstanceCount`, `AddMaterial`).
- A dynamic slot is a row of a seat its owner holds in the composition's one seat space (`SdfSlotSeats`, named by `ISdfSceneEmitter.Seats`); never place an owner's rows after another's count. An emitter taking slots from a second space is refused when the composition is built.
- A reader keyed by instance ordinal, material id or slot takes `SdfProgramDelta.TryChangesFrom` and touches only what it names; with no answer it treats the whole program as changed. A composed program packs each segment's words at its seats in the stream (`SdfProgram.Seated`), but a seat moves when its segment outgrows it and every offset moves when the rooms grow, so never keep a word offset across a program change; take the delta's runs (`SdfProgram.TryAddRunsFrom`).
- A segment states upper bounds for its stream lanes from its instructions as emitted (`SdfProgram.SegmentStartsOf`, `HeapVectorBoundOf`, `SdfAppearance.TailVectorsOf`). A new record kind in the field heap or the appearance heap is added to its bound in the same change, or the pack refuses the segment (`SdfProgram.Seats.Allocate`).
- `world.budget` prints the proof on its render line: emissions (whole, standing), segments emitted, kept, dropped and settled, and the seats with their free runs. One body's form switch reads one segment emitted at admission, one dropped at release, and the whole count standing.
- Before the emission, a change reconciles what it names. `WorldSceneEmitter.PrepareRegistrations` sorts what moved: a document component (the definition, its frames, a response, the code, a preview) reconciles every row and body (`WorldCreationInstances.Reconcile`); the audience overlays alone reconcile only the static copies (`WorldRigidAssets.PresentOverlays`), since nothing else reads them; a body component (the roster, the authority's declared set, the census's scales, cases and worker landings, the forms' drawn state) reconciles only the bodies the client's appearance journal (`IWorldStampSource.AppearanceChanges`) and the census name (`WorldBodyStampCensus.TryRefreshChanged`, `WorldCreationInstances.ReconcileBodies`). The pool's indexes are kept by entry (`Place`, `Vacate`, `Index`), so a new input a reconcile reads that no journal names must be added to a journal, or the narrow path misses it. `world.budget`'s stamp pool line counts the reconciles and the placements, bodies, registrations and rigid templates they visited (`WorldCreationInstances.ReconcileWork`); a suit switch reads the same counts in a lab and in the gallery. A pack visits only the registrations something woke (`WorldCreationInstances.Awake.cs`): `world.counters` names each cause as `sdf.creations.woken.*` (carried, bodies, state, every-pack, read-bodies, due, shown) and counts the packs that visited every entry as `sdf.creations.packs.whole`.
- For a riding copy, collect bound rows from the attachment with `WorldStateDocumentValues.CollectReferencedRows` at placement. Keep the carrier subscription when `WorldAttachedPose.IsRiding` suppresses the draw. Check visits with `world.counters sdf.creations`.
- What a form's registration derives from its creation and look is derived on a worker before the census stamps the body with it (`WorldLookCompositions.TryPrepared`, the one path for plain looks and compositions); the body keeps its old stamp meanwhile.

## Which dispatch owns the code

Resolve the dispatch in `SdfWorldPasses` before editing an include. Mesh visibility, surface reconstruction, ambient occlusion, view shading and resolve have separate dispatches. Inspect both the writer and reader of an intermediate image. Shadow cascades, retained updates and the distant map each have a separate producer. [Lighting and shadows](../../../docs/rendering/sdf/reference/shading-ao-shadows.md)

## The world's shadows

Follow shadow anchors, retained refresh and cascade planning in `SdfWorldPasses` before changing a shadow reader. Inspect the planned cascade and updates with `world.budget` and a pass capture. [Shadows](../../../docs/rendering/sdf/reference/shading-ao-shadows.md)

## Editing kernels

Use `world.shaders.reload` for kernel edits against a checkout World. Check live shader status after reload. Host layout, generated interfaces and pipeline registration changes require a rebuilt World. Keep bindings and access transitions on the existing generated interface and recorder paths. Review both backend paths for barriers, buffer ranges and resource lifetime.

Build with `dotnet build src/Puck.SdfVm -c Release -nodeReuse:false`, which runs DXC. A Windows build of one project makes DXIL only, so a Vulkan run needs `-p:PuckShaderSpirvEnabled=true` or a solution build. After a reload, `world.shaders.status` reads `unchanged` when no shipped kernel compiles the code you edited. Raster stages (`SdfMeshRasterPass`) are composition-owned and need a rebuilt host.

Driver hazards every kernel edit respects:

- One `mapCore` call site per kernel; more samples go through the rolled `[loop]`. Never `[noinline]`: a real SPIR-V call loses the device on NVIDIA Vulkan.
- One walk in `mapCore`: NVIDIA D3D12 on Turing takes a second walk for instanced programs too. The walk is one loop with one shape site; a phase that loops on its own, or a second shape site, multiplies WARP's compile time ([WARP's quadratic JIT](../../../docs/upstream/warp-jit-quadratic.md)). Read a kernel's loop-weighted size with `puck shaders loop-weight <kernel>.dxil` before and after a change to the walk.
- No signed `%` of a value that can be negative: `OpSRem` is wrong on NVIDIA Vulkan. Lift to non-negative and wrap as `uint`, as `sdfMeshIrradianceSlot` does.
- Index local arrays by constants only; a dynamic index spills to local memory on NVIDIA Vulkan.
- A fragment stage addresses per-pixel storage only under `!IsHelperLane()`. Check `sdfScreenSurfaceShades` before a screen-table read. Read a hit through `sdfMeshResolveHit`. An out-of-range read returns zero on D3D12 and loses the Vulkan device.
- Read a draw's mesh words, mesh flags, material base, band and box through its look entry (`sdfMeshLookWord`, `sdfMeshLookFlags`, `sdfSelectionBox`), never from the record, and reject a draw whose entry does not show (`sdfMeshShows`) before reading an address. Key a history by `sdfMeshSurfaceGeneration`, which a change of look moves without a record write.
- Include shared headers as `Shared/<name>.hlsli`, never `../`.
- Keep control flow uniform around barriers and groupshared gathers. Every kernel that counts work reaches `puckCountWork`'s group barrier, so a lane with nothing to shade stays, inactive, rather than returning while the rest of its group goes on (a pixel another kernel owns, `shadesPixel` in `sdfViewsStage`); only a whole group may leave early, as a binned group past its range's tiles does in `sdf-pixel-entry.hlsli`.
- Combine dispatch-wide flags computed before a groupshared fill or barrier with `and()` and `or()`, never `&&` or `||`, the shared predicates they call included (`worldFinalShadingMode`, `sdfDebugComposesFinal`, `sdfViewsRateDecides`). On scalars `&&` and `||` short-circuit into a branch, and NVIDIA D3D12 on Turing then miscompiles the fill behind it ([the tile fill](../../../docs/upstream/nvidia-turing-resolve-fill.md)). Per-lane conditions (a hit, coverage) keep `&&`, and so does a uniform operand that guards a call with outputs.
- Visit the distinct values of a wave's lanes with a loop every lane stays in, exiting on a wave-uniform value and bounded by `WaveGetLaneCount()` visits, so it ends on any device whatever its wave width or wave-op behaviour (`puckCountDetail`, `sampleScreenSource`). No loop's exit may wait on another group's progress. DXC's `-O3` deletes the waterfall form, `if (WaveReadLaneFirst(x) == x) { …; break; }`, where only the matching lanes leave, so every lane runs the body as one; SPIR-V keeps it, so only D3D12 misbehaves.
- Do not have a wave's first lane make a read for the others (`if (WaveIsFirstLane()) { x = read(key); }` then `WaveReadLaneFirst(x)`) where the read, or the code after it, branches on `key`. DXC's `-O3` threads those branches and copies the wave read into the first lane's own paths, where the lanes no longer meet: every other lane reads among its own and gets the value it entered with, silently. Read on each lane instead, and skip a read by a per-lane branch (`sdfResolveTemporal`'s generation). A first-lane branch that holds one atomic and no return is safe (`PUCK_DEFINE_GROUP_APPEND`, `sdfProbeMissAppend`). To check a kernel, `dxc -dumpbin` its `.dxil`: a `waveReadLaneFirst` of a constant, or more of them than the source has, is a copied read.
- Bound every loop whose exit is a computed value (a float compare, a wave result, a groupshared counter) by its documented maximum, counted lane-locally, so it ends on any conforming device ([the hazard](../../../docs/development/hazards.md#a-gpu-loop-whose-exit-rests-on-float-or-wave-semantics)). The recorder names every dispatch, copy and clear as a step of its pass, a dispatch after its bound pipeline, so a stalled queue's breadcrumbs name the kernel; `SdfGpuWorkRecording.Step` names a run of them, such as the capture copies.

The upstream defects behind the NVIDIA Vulkan rules are in [NVIDIA Vulkan SPIR-V defects](../../../docs/upstream/nvidia-vulkan-spirv-defects.md).

## Performance and cost

Use `world.gpu-timing`, `world.budget`, `world.residency`, and `host.memory owners` to find the work and charge. Use `world.counters` to compare the amount of work submitted at matching endpoints.

Keep a view pass on `SdfViewRecorder`. Extend its own `SdfWorldTables.PassSignature` when its inputs change and `ReadSignatureOf` for sampled images. `SdfWorldPasses.PassesStand` replays those decisions for the submitted instance. Read the fitted `m_view.View` for constants and bindings.

For a rare long frame:

- `world.gpu-timing`'s `held-spike` keeps the longest host interval since the readout turned on, with its GPU frames around it. The [queue rows](../../../docs/reference/cli.md#puck-benchmarkthe-route-benchmark) split each interval between frame ends. Check `unmarked` for gaps inside submissions. The upper bound on idle time can include presentation and other unmeasured work.
- `host.frames` names the worst iterations' parts, and a fence wait of 20 ms or more names its `fence-site`.
- Any frame-thread step of the pack that runs 10 ms or more writes an `[sdf.pack] long` line to stderr naming its sub-steps (`LongSteps`). The steps covered are the residencies' packs, a pack's opening (`long begin`) and its table preparation (`long tables`: reserve, reload, screens, texts, program, surfaces), the mesh staging, the store's plan and apply, and an upload's open, record, close and serve, with the open's own steps (`long open`, the owed copies among them) and the recording's (`long record`); `[gpu.mapped] long map` covers placement and preparation, `[gpu.mapped] long issue` covers the submitter’s native bindings and `[d3d12.heap] long create on <thread>` covers heap creation.
- One unit of the background GPU work's service (a take, a take and its recording, or a completion) that runs 10 ms or more on its thread writes `[sdf.gpu-work] long <service> <unit> <ms> on=<thread> pump=<budgeted|driven>`, naming the client and job kind behind a long `serve`. The frame's own pump answers completions for `SdfGpuWork.HostBudget` (at least one) and records for at most `SdfGpuWork.MostHostBudget`; the rest waits for the host's wait or the next pump.
- No frame-thread step waits on the bake's gate behind a worker: the capture's dress stands on the rows it drew last (`[sdf.dress] long held over`, counted as `sdf.residency.dress.held-over`, at most three frames in a row), a resumed lattice's take defers, the residency's observation and exchange defer up to three frames, and the lighting's pacing read takes a held gate as meshes still owed (`SdfMeshPathBake.IrradiancePendingUnlessHeld`); tick-locked and lighting-converged frames still wait, so their answers never depend on the workers' timing.
- A warm-loop check matches `bake-begun` to a prior `bake-ended` with `Ready` or `Empty` by identity, geometry and tier. Separate live inputs and equal rungs. Check `work-budget` for the owed floor, the holder and its credit. A waiting refinement has no veto over a fresh admission.
- The capture writes the same lines for its own steps: `[sdf.capture] long prepare`, `long emitters`, `long pack`, `long finish` and `long publish`, `[world.scene] long prepare`, `long reconcile` (the scene emitter's whole reconcile, with `cause=` naming what forced it: a document component, `holdings` or `bodies-unnamed`) and `long body reconcile` (its reconcile of named bodies), `[world.scatter] long update` (streamed scatter), `[sdf.dress] long` (with the groups it walked, the records it bound, the look entries a change of look wrote (`relooked`), the records a group laid from empty, a change of stride, pages laid again into one and a change of copies bound (`laid`, `restrided`, `relaid`, `reseated`), and the retier replacements set in their predecessors' places; `long whole <reason>` when it walked every group, and why), and the bake's `[sdf.bake] long frame`, `long restart` (every group planned again), `long adoption of changes` (only the groups a program's change set reaches; `world.residency`'s `adoptions`, `adopt-placed` and `adopt-kept` count them) and `long gate wait` (a wait of 10 ms or more for the bake's gate, with the holds it stood behind by site and thread; a take never waits: one that finds the gate held defers, is offered again when the hold ends, and is counted in the done line's `frame-gate=[…,deferred:]`); `[sdf.pack] long program` names a program upload's steps and says when it wrote the whole program. Read them (`host.log`, or the World's stderr log) before guessing which step a long capture part is.
- A change of the program (a body's form switch, an attachment swap) is measured as a window over the switch: `puck bench frames <lab>.puck --plan worlds/debug/labs/moth.sweep.json --window` (or `attachments.sweep.json`) reports the frame thread's own work as `<stop>.window.produce-work.*`, and `world.budget`'s segment counts (emitted, kept, dropped) beside its whole emissions say whether the switch emitted one segment or the program.
- Where no line names the time, sample the frame thread (`dotnet-trace collect -p <pid> --profile dotnet-sampled-thread-time --format Speedscope`) and total only the frames whose work outside `GpuBatchedSubmissionFence.Wait` is long: the sampler slows the World, so most frames it shows as long are waits on the fence. Take milliseconds from an unprofiled run, and confirm a lock wait it shows with the gate's own line.

The frame thread never makes a device memory block: a frame-thread path that creates GPU memory and can wait a frame enters `GpuMemoryProvisioning.Defer()` and handles the deferred refusal (`GpuMemoryRefusedException.Deferred`) by asking again later. Buffers and images, depth and render targets included, are placed in pooled blocks on both backends, so their creation honours it (a Direct3D 12 texture on a shared heap stays committed and does not). For an optional product, `GpuMemoryProvisioning.TryDeferred` returns null on either deferral or hard memory refusal. `SdfWorldShadows` counts the missing layers in `memory-waits` and retries on the next upload. `world.counters gpu.blocks` shows blocks made on the placing thread against the provisioning thread. [The mapped backing](../../../docs/rendering/sdf/handbook/frame-rendering.md#the-mesh-regions-mapped-backing)

Read registers and spills from the driver's own statistics:

- `world.shaders.status` prints `registers`, `waves`, `spilled`, `private` and `shared` per specialized kernel on Vulkan (`statistics=none` on D3D12).
- `puck kernel-statistics [--directory <passes>] [--kernel <stem>]` prints the same headless.
- `--capture-tool renderdoc` or `--debug-layers` writes one `[pipeline-statistics]` line per compute pipeline.
- On NVIDIA, `Local Memory Size` carries its bytes in the low 32 bits.

Occupancy is a capacity measure. Compare dispatch time and work on the target device before changing a register budget or workgroup shape. On NVIDIA the `groupshared` bytes a kernel declares cost nothing up to a limit and past it cut how many of its groups run at once. Padding the surface kernel (16 by 16 groups, 9 KB) on the RTX 4070 under Direct3D 12 left its pass unchanged at 13, 17 and 21 KB and took it from 3.3 to 5.5 ms at 26 KB. Keep every kernel under 16 KB: a queue in group memory holds each job's identity (a lane, a role) and its reader derives the rest again, never the job's payload. Read `shared` after any change that adds group memory to a kernel. On RADV the bound is the register count instead (`subgroups per SIMD` follows the VGPRs, and the surface kernel's 9 KB leaves room), so the same kernel is read by its registers there. Price reconstruction against keeping the job in its lane, as the surface pass does from classification through filtering. The surface pass counts blocker taps as steps and the views filter counts light directory entries read, once when two boxes share a range. For bake diagnosis, use `puck mesh audit` and a private cache to reproduce a cold run. [GPU measurement](../../../docs/rendering/sdf/handbook/performance.md)

Comparing two kernel trees or two builds:

- To isolate work in `views-filter`, change the producer in `sdf-views-filter-stage.hlsli` alone. Write `SdfViewsEdgesNone` for an omitted search and neutral values for an omitted window. Use `sdfViewsUnlitTileLights` on active tiles for empty lists. Simply skipping a writer lets views follow stale offsets after the light pool changes size. Read both filter kernels and the four bin counts. A change in the picture can change the next frame's rate, so compare like populations.
- Swap kernels on one World with `world.shaders.reload <tree>`, where the tree is a copy of `src/Puck.SdfVm/Assets/Shaders` and `src/Puck.Shaders/Assets/Shaders` under one root (`git archive <commit> <both paths> | tar -x -C <root>`), and read only once `pgrep -x dxc` prints nothing: a reload compiles every shade unit again, and until they land the views pass runs its interpreted fallback, far slower.
- The gallery's day moves the light, and a still view's lighting keeps settling after a reload. Set the day (`world.state.cell.set day $value 0.5`), wait a few hundred ticks, and judge a look only after the lighting has had its time.
- A preset that runs dynamic resolution holds the frame by its grid, which hides a pass's gain. Take a pass or frame verdict with `world.render-scale auto off` (the benchmark's `--setting`), and read `world.render-scale` for the grid a frame time was bought at.
- Time a tree at a pose with presentation unbounded: start the World with `puck_world_start`'s `windowed` and `unbounded`, then `world.unbounded on`. A paced queue idles between frames and the frames after an idle gap cost more, so a paced window's mean mixes two GPU states and a tree that lightens one pass reads the others heavier.
- Arm compared benchmark runs at one tick (`--at 4800`): a warm store arms a route seconds after boot, and a checkout World's first forty seconds cost several times the CPU.
- `world.residency`'s shadows line splits the shadows' GPU time by step (`gpu-steps`).
- A frame whose views interpret a program is several times slower than a specialized one. `world.counters sdf.residency.shade` counts the frames and programs that fell to the interpreter; `interpreted.held` is the part whose program had a unit before, which should read zero in play, and the `moved.*` kinds name the variant flag behind each successor or dropped unit. A unit stays in service while it serves the frame (`SdfShadeKernels.Serves`, enforced only in `SdfWorldResidency.Keeps`); its exact replacement builds behind it ([the decision](../../../docs/decisions/rendering.md#authored-shading)).

For PIX or RenderDoc, select the capture tool before device creation and use `gpu.capture <path>`. Use a presented frame sequence for temporal defects and a settled capture for still comparisons. Name pass, view and resource in the lead's run request. [Verification](../verification/SKILL.md#readings-and-measurement)

## Other pages that own the detail

- [Rendering decisions](../../../docs/decisions/rendering.md) and [residency decisions](../../../docs/decisions/residency.md).
- [Lighting and shading handbook](../../../docs/rendering/sdf/handbook/lighting-and-shading.md).
- [Direct3D 12](../../../docs/rendering/directx.md) and [Vulkan](../../../docs/rendering/vulkan.md) backends.
- [`Puck.SdfVm` README](../../../src/Puck.SdfVm/README.md) and its [shader README](../../../src/Puck.SdfVm/Assets/Shaders/README.md).
- [GPU support and shader builds](../../../docs/development/contributing.md#gpu-support-and-shader-builds).

## Route adjacent work

| Skill | For |
|---|---|
| [sdf-authoring](../sdf-authoring/SKILL.md) | Creation geometry, blending, materials and rigs. |
| [puck-world](../puck-world/SKILL.md) | Scene inputs and World attachment. |
| [physics](../physics/SKILL.md) | Contact against authored fields. |
| [platform](../platform/SKILL.md) | Window, display and external capture seams. |
| [dotnet-performance](../dotnet-performance/SKILL.md) | CPU hot paths. |
| [verification](../verification/SKILL.md) | GPU leases, captures and verdicts. |
