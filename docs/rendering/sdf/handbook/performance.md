# SDF performance

A frame's work is distributed across the fixed render passes, and its shape
reveals the bottleneck. A scene can be *shading-bound*, *raster-bound*,
*bake-bound* or *pace-bound*; each regime responds to a different fix. This
chapter explains how to measure a frame in a running world, how to read what
you measure, and why the kernels are shaped the way they are.

[SDF frame rendering](frame-rendering.md) describes what each pass does and what it scales
with. Absolute counts depend on the resolution and the scene; the useful
comparisons are the *ratios* between passes and the *slopes* under
load.

## The measurement loop

The outcome is elapsed time: the delivered frame rate and worst frame against
the frame bar, read from `host.frames` and `world.gpu-timing` on a quiet
machine. The deterministic work counters and the kernel disassembly explain
where the time went and what a change moved. Measure in a running `Puck.World`
session, before and after a change, on the same scene and camera pose:

```text
world.cadence off
world.counters gpu
world.budget
```

- **`world.cadence off`** makes every frame render. With the cadence gate on, a
  frame whose render inputs match the previous one keeps each view's retained
  output, so a still scene would read near zero.
- **`world.counters gpu`** echoes what each render node counted for its newest
  completed submission: per labeled pass (the residency's `fillers`, `upload` and
  `environment`, then each view's `mask`, `bake`, `shadow-near`, `shadow-far`,
  `shadow-second`, `mesh`, `pyramid`, `surface`, `views`, `resolve` where the view reduces
  or reconstructs, `sky` and `composite`) the dispatches, draws, barriers, binds,
  push-constant bytes and uploads it recorded and the march steps, shape
  evaluations, texels written, sky evaluations, hashes and texture loads its
  kernels counted, or `skipped` for a pass that did not run, and, for a
  render-graph instance's node, `owned-bytes`, the GPU memory the node holds
  now. The recorded counts are exact and the same on every backend for the same
  inputs, and the kernels' counts the same on every run of one backend, so a
  change that moves one is a real change in work, with none of the averaging
  a timing sample needs. The section's
  header names the device (backend, adapter, PCI ids, driver and API versions),
  so a reading carries the machine that made it. Without the `gpu` filter,
  `world.counters` also prints every other counter source the World
  registered, one section per source, and `--json` prints the same readout as
  one line of JSON. A world with many render-graph instances prints hundreds
  of kilobytes of `gpu` lines, so narrow the reading to what the question
  needs: `world.counters gpu summary` prints one `draws vertices texels
  dispatches` line per node, `node <name>` keeps one node and the nodes under
  it, `pass <label>` keeps one pass (`sdf.world$mesh`) in every node that has
  it, and `counter <prefix>` keeps the counts under a name prefix (`vertices`,
  `draws`). The options combine, and a text reading past 131,072 characters
  prints the summary form under a note that says so. A text reading also folds
  the nodes with no completed submission, the passes that did not run or counted
  only zeros and the all-zero detail rows into one closing
  `idle: <reason> <n> <family>s, … (… use 'all' to list)` line, so a world's
  idle machine screens and unrendered nested views do not bury its own passes;
  `all` lists everything, naming a node lists it whole, and `--json` never folds. `puck counters` runs an authored workload offscreen on both
  backends and checks these counts agree, and `puck counters compare` holds a
  report from before a change to one from after it, pass by pass; see the
  [CLI reference](../../../reference/cli.md#puck-counterswork-counter-collector).
- **`world.gpu-timing`** times every pass on the queue and names everything
  else the queue ran beside them, so a frame's milliseconds add up. After the
  pass lines come `upload/<residency>` (each residency's frame upload a
  presented frame, split into `copies`, `still`, `pose` and `shadows`),
  `background/<kind>` (the background jobs of each kind) and `untimed` (queue
  time no timestamp covers: barriers and commands between the timed spans, or
  idle). The `frames` line splits each frame's `end-to-end`, the queue's span
  from the previous frame's last pass to this one's, as
  `passes+upload+background+untimed`, each upload or job counted in the frame
  its span began in; on a saturated GPU end-to-end matches the host's interval,
  so a large `untimed` there is work no timestamp covers rather than idle. The
  slowest frame lists its passes, uploads and jobs one by one. The background
  budget reads the same frame, passes and uploads together
  (`SdfGpuWorkBudget.Uploaded`), and `world.budget`'s `work-budget` prints it as
  `frame-gpu` with its `frame-upload` part.
- **`world.budget`** prints the compose-time cost sheet: live program words and
  instances, the global step scale, the volume table's held media against its
  entries with the idle and dropped ones, scoped field clamps, the
  program's directory segments (rigid ones counted), and the mesh region's
  bytes and draws. Confirm that the scene submits the geometry you think it
  does before you believe a count.

Compare the whole frame, not one pass. Counted work says what changed and
timing says whether it paid. When a counted-work comparison alone cannot
answer the question (e.g. two dispatches with the same counts but different
code), read the kernel disassembly, trace the code path, or time the frame.

`gpu.shapes.evaluated` and `gpu.march.steps` measure the bake's field work,
which a settled frame does not do; the raster passes' `texels.written` count
the fragments they shade, and the surface and views passes' the pixels they
write.

## Four ways a scene is bound

Every scene falls into one of four regimes, and the *first* diagnostic question
is always which one you're in—because the fix for each is different.

```text
  shading-bound ── the surface and views passes are the wall.
                   More lit pixels, more lights and volumes, a larger grid.
                   Fix lives in the shading epilogue and render scale.

  raster-bound  ── the mesh and cascade passes are the wall.
                   More triangles drawn, three cascades a frame.
                   Fix lives in the bake's resolution and the cascades.

  bake-bound    ── none in the frame: the bake runs as background GPU work,
                   at the share the frame leaves free (SdfGpuWorkBudget.Share); a settled scene has none.

  pace-bound    ── none. The GPU is idle; the frame rate is the
                   present cadence, not the render cost.
                   "Faster" here means nothing until you uncap the pacer.
```

Pace-bound is the trap. A light scene can take a small fraction of the frame
interval in GPU time and still report exactly the pacer's target rate, because
the rate it reports is the display cadence, not the engine's. `world.fps`
echoes both the measured rate and the pacer's current target; when they agree,
the pacer, not the render work, sets the rate, and the scene is pace-bound.
**Never optimize a pace-bound scene:** you'll move a number that measures your
monitor.

## Why the frame's kernels hold no interpreter

The SDF field is a program a shader walks at runtime, and an interpreter kernel
is **one kernel that must be able to execute every op**. The compiler
allocates registers for the *worst case* the kernel contains—so an op a
program never emits still costs, because its `case` in the switch inflates the
kernel's register footprint, which lowers how many threads run concurrently
(the **occupancy**). That is why the frame keeps the interpreter in one
kernel, the bake, which runs only while a bake is pending and within a fixed
budget of field evaluations a frame, and why the surface and views kernels,
which run every frame over every pixel, read only the rasterized mesh and the
record and compile no field walk.

## Diagnose a rendering cost

When a frame is slower than it should be, three techniques in sequence find the
cause almost every time.

**1. Scaling ladders.** Run the same workload at increasing counts—×16, ×64,
×256, ×1024—and read the *slope*, not any single number. A cost that grows
linearly with count, one that plateaus, and one that's flat are three different
problems.

**2. Toggle A/Bs.** Flip one live lever and re-measure: `world.shadows`,
`world.ao`, `world.indirect` or `world.render-scale`. One lever per
measurement isolates one variable against *this* content.
`world.debug-view depth` isolates the raster from shading.

**3. Pixel scaling (render scale).** Drop the internal resolution a tier with
`world.render-scale` and re-measure. If the surface and views passes speed up
proportionally, you're **shading-bound**—the cost is per-pixel. If the frame
barely moves, the cost lies with the triangles drawn, in `mesh` and the
cascades, which do not scale with the view's grid.

## Measurement conditions

The same discipline applies whenever you compare `world.counters gpu` counts by hand:

- **Compare a scene against itself.** Every scene bakes and draws a different
  workload, so a gap between two scenes' counts says nothing on its own;
  compare the same scene's counts before and after the change under test.
- **Hold the camera still, or drive it by frame index.** A wall-clock-eased
  camera renders different poses on a fast configuration than on a slow one,
  so the comparison measures framing as well as cost.
- **Hands off the machine is still good practice** for the codebase and disk
  state a build reads, even though `world.counters gpu`'s counts are unaffected by
  concurrent load; the supported hardware floor is in the
  [contributing guide](../../../development/contributing.md).
- **Read `world.fps` for the delivered rate.** It is the present pacer's
  signal: under vsync it reports your monitor's cadence rather than the
  engine's cost, so uncap the pacer or read `world.gpu-timing` and the counts
  to see the cost beneath it.
- **Read `host.frames` for the worst frame.** The windowed host keeps a
  timeline of its last 4,096 iterations; `host.frames reset`, a wait, then
  `host.frames 600` gives the interval's distribution, the most work an
  iteration did, how late the pacer woke, and each slowest iteration split into
  simulate, begin, produce, present and wait, with its garbage collections
  ([Puck.Launcher](../../../../src/Puck.Launcher/README.md)). A spike whose
  produce phase is large is CPU work on the frame thread; one whose wait is
  large and late is the pacer.

---

## Related resources

- The passes, what each scales with, and how the work counters attribute to
  them: [SDF frame rendering](frame-rendering.md).
- The shading terms these levers isolate:
  [Lighting and shading](lighting-and-shading.md).
- The live levers and cost readings for kernel work:
  [performance and cost](../../../../.claude/skills/rendering/SKILL.md#performance-and-cost).
