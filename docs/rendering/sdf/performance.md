# SDF performance

Every frame in Puck flows through three predictable GPU workloads: one shared residency upload (including shared shadow cascades), optional budgeted background jobs such as mesh baking and irradiance probe tracing, and each active view's `sdf.world` pass chain. Seeing where milliseconds and work counts accumulate across those stages immediately identifies what limits your frame—and each bottleneck requires a completely different fix.

This guide introduces Puck's GPU measurement loop, explains how to interpret `world.gpu-timing`, `world.counters`, `world.budget`, `world.residency`, and `puck shaders statistics`, shows how background GPU work shares one queue without stalling presentation, explains why per-pixel frame kernels keep the SDF interpreter out of the shader, and lays out the hygiene rules that produce trustworthy before-and-after benchmarks.

For the full pass breakdown, see [SDF frame rendering](frame-rendering.md). Absolute frame times vary across GPUs and resolutions; focus on **ratios between passes** and **scaling slopes under load**.

## The measurement loop

A bare frames-per-second readout hides too many variables at once: display refresh caps, GPU boost-clock shifts, background bake jobs, and CPU stalls all collapse into one noisy number. Effective optimization separates **outcome** from **cause**:

- **Outcome (elapsed time):** Delivered frame cadence, worst-frame spikes, and GPU queue milliseconds from `host.frames` and `world.gpu-timing` on an unbounded, quiet session.
- **Cause (deterministic work and shader pressure):** Exact draw, vertex, dispatch, and texel counts from `world.counters gpu` (or `puck bench counters`), scene scale sheets from `world.budget` and `world.residency`, and hardware register statistics from `puck shaders statistics`.

```mermaid
flowchart TD
    Prep["1. Pin conditions (unbounded, cadence off)"]
    Base["2. Capture baseline (gpu-timing, counters)"]
    Regime["3. Classify bottleneck (bake, raster, shade, host)"]
    Change["4. Toggle one lever or apply one change"]
    Compare["5. Compare full-frame time and counts"]

    Prep --> Base
    Base --> Regime
    Regime --> Change
    Change --> Compare
    Compare --> Regime
```

In a live windowed `Puck.World` session launched with `--unbounded-presentation`, stabilize your environment before recording baseline numbers:

```text
world.unbounded on
world.cadence off
world.render-scale auto off
world.gpu-timing on
world.counters gpu summary
world.budget
world.residency
```

| Console or CLI tool | What it measures | When to reach for it |
|---|---|---|
| `world.cadence off` | Forces every frame to render instead of reusing standing images. | Essential whenever profiling a stationary pose; otherwise settled views skip passes and report near-zero GPU work. |
| `world.gpu-timing` | Per-pass GPU milliseconds, residency upload breakdown, background spans, queue `unmarked` and `idle-upper-bound` gaps, `queue-median`, adapter clocks, and `held-spike`. | First stop for wall-clock GPU cost and verifying that the GPU stayed loaded between submissions. |
| `world.counters gpu` | Deterministic draw, vertex, dispatch, barrier, texel, march-step, and `owned-bytes` counts per node and pass. | Proving whether a change actually eliminated GPU work independent of boost-clock drift. |
| `world.budget` | Live scene scale sheet: program words and segments, `queryStepScale`, mesh region usage, attachment bytes, shade specialization coverage, and volume tables. | Confirming the scene submits the expected geometry, lights, and shading paths before trusting timings. |
| `world.residency` | Mesh bake activity (`restarts`, `resamples`, `adoptions`, `coalesced`), shadow step times, frame-sampled churn, and background budget telemetry (`work-budget`, `frames-behind`, `gpu-work`). | Diagnosing background bake pressure, shadow upload cost, or why meshes and probe updates waited. |
| `puck shaders statistics` | Headless Vulkan driver report of `registers`, `waves`, `spilled`, `private`, and `shared` memory for each compute kernel. | Inspecting occupancy, VGPR pressure, and `groupshared` usage without launching a full world. |
| `host.frames` | Rolling 4,096-frame CPU timeline breaking worst frames into `simulate`, `begin`, `produce`, `present`, `wait`, GC pauses, and long `fence-site` waits. | Isolating host-thread stalls, GC spikes, or frame pacing jitter. |

### Reading `world.gpu-timing`

`world.gpu-timing` accounts for every millisecond between consecutive frame completions so no cost vanishes into gaps:

- **View passes (`<node>/<pass>`):** Reports `per-submission`, `median-submission`, `per-presented-frame`, and `max-submission` milliseconds for each timed render-graph pass.
- **Residency uploads (`upload/<residency>`):** Breaks per-frame shared scene work into `copies`, `still`, `pose`, and `shadows`, because shared shadow cascades run during upload before any view records.
- **Background jobs (`background/<kind>`):** Tracks asynchronous GPU tasks such as mesh baking and irradiance probe tracing submitted through `SdfGpuWork`.
- **Queue breakdown (`queue` and `queue-median`):** Partitions `end-to-end` time into `passes + upload + background + unmarked + idle-upper-bound`:
  - `unmarked` measures barriers and commands executed *inside* timed submissions.
  - `idle-upper-bound` bounds gaps *between* timed submissions (including present waits on paced displays).
  - Diverging `queue` mean and `queue-median` values immediately expose bimodal windows where the GPU shifted between boost states or intermittent spikes.
- **Adapter telemetry and timelines:** Displays GPU clock, utilization, presentation mode, and active `render-scale`. On paced sessions idling 1 ms or longer, `world.gpu-timing` emits an explicit `!!` warning because averages mix cooled-idle and full-load clocks. `held-spike` retains the worst host interval since timing started alongside its surrounding GPU frames, and `world.gpu-timing timeline` prints every span in chronological queue order.

### Reading `world.counters gpu` and `puck bench counters`

`world.counters gpu` prints the latest completed submission of every render node stamped with adapter, PCI ID, driver, and API version metadata. Host-recorded counts (draws, vertices, dispatches, barriers, binds, push-constant bytes, and uploads) match identically across Direct3D 12 and Vulkan for identical inputs, while GPU kernel counts (`gpu.shapes.evaluated`, `gpu.march.steps`, `texels.written`, sky evaluations, hashes, and texture loads) are deterministic on a given backend.

Each residency's upload node (`sdf:world` for the primary world) reports table copies, mesh posing, and shared shadows, while every view instance reports its `sdf.world` passes and retained `owned-bytes`:

- **Core opaque chain:** `sdf.world$mesh`, `sdf.world$pyramid`, `sdf.world$surface`, `sdf.world$views-probes`, `sdf.world$views`, `sdf.world$sky`, and `sdf.world$composite`.
- **Optional feature passes:** `views-reflections` (screen-space reflections), `views-bins` and `views-filter` (tiled shading), `glass-clear` through `glass-shade` (scenes containing glass), `resolve` (upscaling or temporal reconstruction), and `bloom-down-*`, `bloom-up-*`, and `display` (optical bloom and display encoding).

Because multi-view worlds generate lengthy reports, filter `world.counters` interactively:

```text
# One draws/vertices/texels/dispatches line per node
world.counters gpu summary
# One node and its nested sub-views
world.counters gpu node world
# One pass across all active views
world.counters gpu pass sdf.world$surface
# Counters matching a prefix
world.counters gpu counter vertices
# Transfer ledger summary
world.counters gpu transfers
# Start a delta measurement window and read counts since mark
world.counters mark
world.counters sdf.residency.shade since
```

Text readouts fold idle nodes, skipped passes, and zero detail rows into a closing `idle: ...` summary line (pass `all` or name a specific node to expand; `--json` never folds), and outputs larger than 131,072 characters switch automatically to `summary`. For automated cross-backend regression checks, collect reports with `puck bench counters` and diff them pass by pass using `puck bench compare`; see [`puck bench counters`](../../reference/cli.md#puck-bench-counters).

> [!TIP]
> Check `world.counters sdf.residency.shade` whenever `views` reads heavier than expected. If authored shading programs fall back to the shade interpreter instead of running compiled specialized units, `views` slows down dramatically—both `interpreted.frames` and `interpreted.held` should stay at zero during normal play.

### Reading `world.budget`, `world.residency`, and `puck shaders statistics`

- **`world.budget`** verifies live scene complexity: program words, instances, materials, retained segment emissions (`whole` vs. `standing`), `queryStepScale` and scoped field clamps, visibility and glass buffer bytes, mesh region usage and draw counts, shade specialization coverage (`interpreted`, `specialized`, `standing`, `pending`, `plain`), irradiance budget, volume table usage (`live`, `idle`, `dropped`), dynamic slots, far distance, and shadow coverage.
- **`world.residency`** tracks runtime mesh streaming, shadow step timings (`gpu-steps`), `frame-sampled` word churn, and the shared background GPU budget described below.
- **`puck shaders statistics`** (`puck shaders statistics [--directory <passes>] [--kernel <stem>]`) compiles each compute shader on a headless Vulkan device and prints driver-reported `registers`, `waves`, `spilled`, `private`, and `shared` memory, matching `world.shaders.status` on a live Vulkan session. Direct3D 12 reports `statistics=none`; pass `--capture-tool renderdoc` or `--debug-layers` to log `[pipeline-statistics]` lines during pipeline creation. On NVIDIA Vulkan, `Local Memory Size` stores its byte count in the low 32 bits.

Always evaluate the **entire frame**, never one pass in isolation. Counters show *what* work changed, GPU timestamps prove *whether* it reduced wall time, and driver kernel statistics explain *why* equal dispatch counts execute at different speeds.

## Background GPU work budgeting

On a single GPU command queue, the hardware finishes whatever background job is already queued before starting the next presentation frame submitted behind it. If a mesh bake or irradiance probe batch takes 20 ms on a 60 Hz display, the player sees an immediate stutter—yet starving background work altogether leaves newly approached rooms bare or unlit.

Puck resolves this tension with `SdfGpuWorkBudget`, a single presentation-wide scheduler shared across every active residency's `SdfGpuWork` service. Rather than guessing fixed batch sizes, it meters background GPU work dynamically using real GPU timestamps and observed display refresh pacing:

- **Live frame share for optional work:** `SdfGpuWorkBudget` continuously tracks the GPU time spent by the frame's own work—every render-graph view plus every residency upload—and grants optional background jobs whatever free headroom remains inside the display period (keeping a small safety margin for barriers and frame-to-frame variance). When frames grow heavier, the background share drops immediately; when frames lighten, it climbs back gradually. A small `1` ms floor per display period guarantees that mesh refinement and lighting updates still trickle forward even when frames fill the refresh interval. Because background spans are timed apart from frame passes, background jobs never shrink their own budget, and dynamic resolution shrinks the render grid only when frame passes alone overrun the display period.
- **Fitting jobs and holding for indivisible work**. Each client slices its next batch with the remaining frame allowance and its measured `SdfGpuWorkRate`. Bake, probe, structure, record-read and upload jobs fit fixed overhead and per-unit cost with `RobustDecayedRegression`. Software and ray-query traces learn separate costs. Each device also separates packed mesh uploads from the frame’s buffer copies. The frame records the byte count and estimate with the timestamp slot, then skips mixed samples containing device-local mesh moves. A long job can still limit the next batch through the recent peak. An indivisible job can hold the budget until the queue drains and it has earned enough credit.
- **Checking the estimates**. In `world.residency`, `estimate-error` lists each client’s `median-error` and the region flushes report `buffer-median-error`. Each compares the pre-submission estimate with the measured duration over the latest 64 jobs. A factor of two counts equally in either direction. A queue without measurements reports `none`.
- **Closed-loop allowance for owed arrival work:** Missing geometry—cold-boot meshes, newly visible portals, first detail landing over a coarse floor, and first-light irradiance probes—uses a separate **owed allowance** (`SdfGpuWorkBudget.OwedAllowance`) steered directly by missed display refreshes rather than frame timestamps alone. Relying purely on timestamps creates a subtle trap: when a GPU sits lightly loaded, drivers lower boost clocks, making light frames measure slower in milliseconds and tricking a timestamp-only budget into throttling even harder. Steering arrival work by real refresh misses breaks that loop: a missed refresh behind owed work halves the owed allowance immediately and holds it down briefly, whereas smooth refreshes raise it steadily toward the GPU's idle headroom while preserving a progress floor.
- **Proportional sharing and withheld frames:** When multiple worlds are visible at once (such as through portals), their residencies divide background GPU time proportionally to their displayed pixel share—never favoring whichever residency happens to pump first. Whenever the host withholds presentation (for example, during a tick-locked or converging capture), no live frame waits behind the queue, so `SdfGpuWork` pumps pending work unmetered.

### Reading `world.residency` budget lines

When bakes feel sluggish or frame pacing hiccups during streaming, inspect these four blocks in `world.residency`:

| `world.residency` block | Key fields to read | What they tell you |
|---|---|---|
| `work-budget=[...]` | `gpu-share`, `frame-allowance`, `frame-gpu`, `frame-upload`, `over-period`, `owed-allowance`, `owed-ceiling`, `clock-share`, `owed-falls`, `missed-refreshes`, `queued`, `holds` / `holding` | Shows the live optional budget (`gpu-share` and `frame-allowance`), how much time frame views (`frame-gpu`) and uploads (`frame-upload`) consume, whether frames are `over-period`, how wide the arrival budget (`owed-allowance`) stands, whether refresh misses tripped `owed-falls`, and whether an indivisible job is currently `holding` the queue. |
| `frames-behind=[...]` | `judged`, `behind`, `missed`, `behind-gpu`, `most-behind` | Counts an upper bound on presented frames that queued directly behind background work (`behind`) and how many exceeded the display period as a result (`missed`). Healthy pacing keeps `missed` near zero. |
| `gpu-work=[...]` | `jobs`, `occupancy`, `budget-holds`, `deadline-holds`, `turn-holds`, `owed-jobs`, `over-allowance`, `over-deadline`, `timestamps` | Summarizes per-residency job volume, whether hardware GPU timestamps are active (`measured` vs. `estimated`), how often work paused for budget, deadline, or multi-residency turn fairness, and whether any job ran past its target allowance (`over-allowance`). |
| `most-job=[...]` & `estimate-error=[...]` | Longest single job duration/label; `most-under`, `most-over`, geometric error | Identifies which specific background job was heaviest and whether the rate estimator is under- or over-predicting GPU cost. |

## Four bottlenecks and the pace-bound trap

Every slow frame falls into one of four bottleneck classes. Identifying the active class first keeps you from optimizing work that is not on the critical path.

| Bottleneck class | Primary symptoms | Key diagnostics to inspect | Where to fix it |
|---|---|---|---|
| **Field and bake** | Growing bake backlog, late-arriving geometry, or heavy `background/bake` spans during streaming or edits. Settled scenes evaluate zero field instructions. | `gpu.shapes.evaluated`, `gpu.march.steps`, `world.residency` (`restarts`, `resamples`, `adoptions`, `work-budget`), `world.budget` (`queryStepScale`, scoped clamps). | Tighten instance bounds and field scopes, avoid whole-program rebuilds, cut resampled field churn, and audit cold bakes with `puck creation stats` and `puck mesh audit`. |
| **Raster and geometry** | `sdf.world$mesh`, `upload/<residency>/shadows`, or `sdf.world$glass` dominate; cutting render scale barely reduces frame time. | `gpu.vertices`, `gpu.draws`, `world.counters sdf.residency` (`mesh.commands`, `mesh.folded`), shadow `gpu-steps`, `world.cull`. | Tune mesh LOD tiers, occlusion culling (`SdfMeshOcclusion`), instanced draw folding, and shadow cascade coverage or update rates. |
| **Shading and bandwidth** | `surface`, `views-probes`, `views-reflections`, `views-bins`, `views-filter`, `views`, `glass-shade`, `resolve`, `composite`, or `bloom-*` dominate; GPU time drops proportionally with pixel count. | `texels.written`, `world.render-scale`, `world.counters sdf.residency.shade`, `puck shaders statistics` (`registers`, `waves`, `shared`, `spilled`). | Improve compute occupancy, keep `views` specialized with zero interpreter fallback, reduce per-tile lights, volumes, or probes, tune quality switches, or lower render scale. |
| **Host and upload** | Heavy `upload/<residency>` spans (`copies`, `still`, `pose`), large CPU `produce` times in `host.frames`, GC pauses, or sporadic multi-millisecond spikes. | `host.frames`, `world.gpu-timing` (`upload/<residency>`, `held-spike`), `world.counters gpu.blocks`, stderr `[sdf.pack] long`, `[sdf.dress] long`, `[sdf.bake] long`, `[sdf.capture] long`, and `[sdf.gpu-work] long` entries. | Cut frame-thread packing and reconciles (`world.counters sdf.creations`), remove managed allocations, and profile with `puck bench route --window` over the stop's plan. |

To prevent the frame thread from stalling on GPU heap creation, device memory allocation paths defer through `GpuMemoryProvisioning.Defer()` so heap provisioning runs off-thread (tracked under `world.counters gpu.blocks`).

> [!WARNING]
> **Watch out for the pace-bound trap.** Under vsync or a frame-rate cap, a light scene finishes well before the display deadline and reports the monitor's refresh rate in `world.fps`. Worse, while the GPU idles between frames, drivers downclock cores and cool caches—so each pass reads *slower* in milliseconds, and making one pass faster can make neighboring passes measure heavier. **Never compare pass timings on a paced queue:** enable `world.unbounded on` and confirm `world.gpu-timing` prints no idle warning.

## Why the frame's kernels hold no SDF interpreter

Understanding why Puck contours SDF programs into meshes rather than raymarching per pixel starts with how GPU compute units hide memory latency.

A GPU keeps arithmetic units busy by scheduling many warps or wavefronts simultaneously on each compute unit—a ratio called **occupancy**. Every active thread reserves its slice of a fixed on-chip vector register file and per-workgroup `groupshared` memory. Compiling a large bytecode interpreter `switch` into a pixel shader forces the compiler to reserve enough registers for the *worst-case* opcode path across the whole switch, even for instructions a scene never emits. That worst-case register footprint crushes occupancy for every pixel on screen.

Puck eliminates that penalty by isolating field interpretation completely from frame rendering:

1. **One interpreter, off the frame path:** The SDF instruction evaluator (`mapCore`) lives exclusively inside background mesh baking, executing only while geometry is pending and strictly inside `SdfGpuWorkBudget`.
2. **Zero field walks per pixel:** Per-frame passes (`surface`, `views-probes`, `views`, `glass-shade`, `composite`) read rasterized triangles and compact visibility records; no SDF interpreter is compiled into them.
3. **Specialized shade units:** Authored custom material programs compile into dedicated specialized kernels via `SdfShadeKernels`, keeping the active unit serving frames while replacements compile in the background so play stays off the interpreter path.

### Hardware occupancy cliffs

Occupancy is a capacity limit rather than a goal by itself—always validate real dispatch timings on target GPUs before restructuring workgroups. Device profiling highlights three concrete hardware limits to respect when editing compute shaders:

- **NVIDIA (`groupshared` cliff above 16 KB):** On NVIDIA architectures, shared memory is effectively free up to the per-SM occupancy boundary, then abruptly cuts concurrent thread groups in half once crossed. On an RTX 4070 under Direct3D 12, growing the 16×16 `surface` kernel from 9 KB to 13, 17, and 21 KB kept timing steady, whereas reaching 26 KB jumped pass time from 3.3 ms to 5.5 ms. **Keep compute kernels under 16 KB of `groupshared`:** store compact lane IDs or roles in shared memory and recompute payload values in registers instead of caching large structs. Verify `shared` in `puck shaders statistics` after every `groupshared` edit.
- **AMD RADV (VGPR register pressure):** On RADV, active waves per SIMD are typically capped by vector register count (`registers`) well before `groupshared` fills. Track `registers`, `waves`, and `spilled` via `puck shaders statistics` and trade register lifetime against cheap recomputation.
- **WARP software JIT complexity:** After modifying `mapCore` or loop-heavy compute shaders, check loop-weighted instruction count with `puck shaders loop-weight <kernel>.dxil` so software JIT compile time stays bounded (see [WARP's quadratic JIT](../../upstream/warp-jit-quadratic.md)).

## Diagnose a rendering cost

When a frame misses its target, four fast experiments isolate the root cause in minutes:

### 1. Scaling ladders

Measure the same scene across stepped counts—×16, ×64, ×256, ×1024 instances, lights, or bodies—and inspect the **slope** rather than a single sample. Linear growth, cache-threshold plateaus, and flat curves point directly to different subsystems.

### 2. Pixel scaling (`world.render-scale`)

Pin automatic scaling off with `world.render-scale auto off`, step the internal render grid down (for example, `world.render-scale 75%` or `world.render-scale 50%`), and compare `world.gpu-timing`:

- If `surface`, `views`, and `views-probes` shrink closely with pixel area, the frame is **shading-bound**.
- If total GPU time barely budges, the bottleneck sits in geometry (`mesh` and residency `shadows`), background work, or host submission—none of which shrink with view resolution.

### 3. Single-lever A/B toggles

Flip one live switch at a time on the exact same camera pose:

- `world.debug-view depth` strips away shading to measure pure visibility rasterization (`mesh` plus `surface`).
- `world.shadows`, `world.ao`, `world.indirect`, and `world.bloom` isolate direct shadows, screen-space ambient occlusion, irradiance GI, and optical bloom.
- `world.cull off`, `world.cull frustum`, and `world.cull camera` quantify the triangle savings from frustum culling and two-phase GPU occlusion culling.

### 4. Live shader reloads, CPU spikes, and automated sweeps

- **Live shader A/Bs:** Swap two shader trees on the same running world via `world.shaders.reload <tree>` (combining `src/Puck.SdfVm/Assets/Shaders` and `src/Puck.Shaders/Assets/Shaders` under one root). Wait until `dxc` finishes and `world.shaders.status` settles before measuring, because reloading recompiles specialized shade units and temporarily runs the interpreted fallback.
- **Rare frame spikes and CPU stalls:** Reset and sample with `host.frames reset` followed by `host.frames 600` to inspect worst-frame intervals split across `simulate`, `begin`, `produce`, `present`, and `wait`, including GC counts and `fence-site` waits of 20 ms or more (see [`Puck.Launcher` README](../../../src/Puck.Launcher/README.md)). A frame-thread routine's run of 10 ms or more is counted, and the longest of each minute so far writes a structured `[sdf.pack] long`, `[sdf.dress] long`, `[sdf.bake] long`, `[sdf.capture] long`, or `[sdf.gpu-work] long` breakdown to `host.log`; a minute later the routine's next run writes the minute's count of runs, of hitches of 50 ms or more, and the longest (`LongSteps`).
- **Automated routes and cold bakes:** Run `puck bench route` for route benchmarks and, with a sweep plan as its route, for scripted camera stops or form-switch windows (`--window`), and `puck bench startup --bake` to measure cold mesh bakes.

## Rigorous measurement conditions

Small GPU wins and regressions disappear into variance unless every confounding variable stays locked. Verify this checklist before recording any before-and-after verdict:

- **Unbounded presentation:** Launch with unbounded presentation enabled and run `world.unbounded on`. Confirm steady adapter clocks, close `queue` mean and `queue-median`, and no idle-gap warning in `world.gpu-timing`.
- **Pinned render scale:** Turn off dynamic resolution with `world.render-scale auto off` (or `--setting "world.render-scale auto off"` in scripted runs) and record `world.render-scale`. Automatic resolution scaling shrinks the internal grid to defend frame time, masking real pass regressions or wins.
- **Cadence gate off on still views:** Run `world.cadence off` so every frame executes all passes.
- **Settled day cycle, lighting, and exposure:** Freeze time of day (for example, `world.state.cell.set day $value 0.5`), wait several hundred ticks for irradiance probes to converge, and pin exposure with `world.exposure pin` before testing bloom or optical passes.
- **Fixed or deterministic camera:** A wall-clock-eased camera reaches different poses on fast versus slow builds, measuring framing shifts instead of shader speed.
- **Warm cache past startup:** Warm shader and mesh caches before measuring, and arm automated benchmarks past boot (such as `--at 4800`) to avoid initial world startup work.
- **Same scene on a quiet machine:** Confirm the `quiet` and `settled` stamps reported by `world.gpu-timing` and `world.counters since`, comparing before and after on identical scenes, poses, and resolutions.

### Device and campaign bars

Engine qualification evaluates frame time, cold bakes, physical memory, and crossings under one measurement contract (`worlds/standard/quality.puck` defines each target's limits):

- **One recipe:** Same build state, quiet machine (`puck lease quiet`), display on and composing, identical camera path, with frame, bake, and memory readings taken in one window.
- **Frame bar:** Worst presented frame stays under the device's `frameBar` at `world.quality high` (or the device's authored table); averages and percentiles explain trends and never qualify a device.
- **Cold-bake ceiling:** a world's whole cold bake from an empty store stays within 10 minutes on the RTX 4070 and 30 minutes on the RTX 2060, on either backend (`puck bench startup --bake`). It is a tripwire, not a target: a change that crosses it is fixed at its cause or reverted, and a bake under it is fast enough to leave alone. Players load packaged meshes and never cold-bake.
- **Memory bar:** Disjoint physical bytes from `MemoryAccount` stay within device limits—RTX 4070: 8 GiB host and 8 GiB device; RTX 2060: 6 GiB host and 4.5 GiB device (read warm on the player channel's prewarmed build under `worlds/standard/quality.puck`'s `rtx2060` 1080p high table with 1024-texel cascades, `skyFieldScale: 0.5`, medium GI, and dynamic resolution; never cold-baked); Steam Deck: 10 GiB combined; Steam Machine: 8 GiB host and 6 GiB device. Water scenes additionally budget <= 8 glass draws, <= 2x output image glass texels, and <= 150,000 water mesh vertices per view.
- **Miss and seam rules:** A missing or evicted group shows its coarsest floor and then sky-colored distance haze, never a hole; level switches cut and late groups fade in; normal-play crossings show zero visual, audio, or control seams.

## Related resources

- [SDF frame rendering](frame-rendering.md) — full pass chain, culling phases, render-scale tiers, and frame-in-flight uploads.
- [Mesh baking and residency](mesh-baking-and-residency.md) — how background mesh bakes, LOD tiers, and sparse GPU backing work.
- [Lighting and shading](lighting-and-shading.md) — shadow cascades, ambient occlusion, irradiance probes, glass, and bloom levers.
- [CLI reference: `puck bench counters`](../../reference/cli.md#puck-bench-counters), [`puck bench route`](../../reference/cli.md#puck-bench-route), [`puck bench startup`](../../reference/cli.md#puck-bench-startup), and [`puck mesh audit`](../../reference/cli.md#puck-mesh-auditbaked-mesh-audit).
- [WARP's quadratic JIT](../../upstream/warp-jit-quadratic.md) and [NVIDIA Vulkan SPIR-V defects](../../upstream/nvidia-vulkan-spirv-defects.md) — backend compiler pitfalls affecting kernel design.
- [`Puck.SdfVm` README](../../../src/Puck.SdfVm/README.md) and [`Puck.Launcher` README](../../../src/Puck.Launcher/README.md) — visibility record layouts and `host.frames` diagnostics.
