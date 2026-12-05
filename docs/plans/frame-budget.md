# The GPU frame's budget

Target on the RTX 4070 at 2560×1440: keep the per-pixel pipeline well inside the 16.7 ms frame bar and under 1,000 MiB of per-pixel screen storage.

## Open steps

1. **Windows allocate by octave:** record native session windows at their render grid into a corner of an octave-sized allocation (`SdfViewSnapshot.ImageWindow`) so resizing a window does not allocate a second graph beside the first; update screen emission, picking and capture readers to map that sub-rect. *Check:* `session` family `allocated` stays within twice `peak` over the route.
2. **A prefiltered environment, if its share is the environment's.** The environment node writes the reflected sky, its panels included, at a few roughness levels, and views takes one lookup. Read first what `SDF_VIEWS_OMIT_REFLECTION` removes, since the switch also compiles out the slots' reflection read (`sdfViewsReflectionShare`) and the lobe's directional albedo. The planes are a second output of the reduction pass (`sdf-sky-environment-reduce`), bound as a World table beside the map; a sky that authors panels keeps the exact panel loop for a mirror. *Check:* `SDF_VIEWS_OMIT_REFLECTION` removes under 0.4 ms.
3. **Coarse-pyramid skipping in reflections:** `views-reflections` currently takes ~28 march steps on floors because near pixels fill coarse nearest-depth cells. Track farthest depth beside nearest (or test coarse levels against the ray's receiver) so `views-reflections` stays under 0.5 ms.
4. **Motion in the sample record:** write per-pixel motion in the surface pass (which already fetches triangle vertices) so `resolve` stops running `sdfPreviousPoint` and `sdfMeshDrawUnmoved` per output pixel where the survey leaves a tile unmarked ([the resolve reads the one survey](#the-resolve-reads-the-one-survey)). *Check:* `resolve` under 0.7 ms standing and moving.
5. **One probe cache per residency:** replace per-view probe histories (~60 MiB per view at 1440p) with one world-space hashed cache shared across views of a residency. *Check:* no view holds a probe history; rated nested views gather only newly entered cells.
6. **Packed integer mesh target:** shrink the mesh visibility target to two integer words (`uint2`, drawing depth from the depth attachment) and update the pyramid, occlusion, probe lookup and reflection passes.
7. **Verify slot limits and built timings:** read `world.gpu-timing` in a quiet window for `surface` (<1.2 ms), `views-probes` (<0.8 ms), `views-reflections` (<0.5 ms), `resolve`, glass pool counters (`slots`, `slots-claimed`, `tiles-unslotted`), and `sdf.world$views-probes` `lights-rounded` / `groups-without-extras` (grow `SdfViewsProbeListedLights` or the extra-slot pool if either is non-zero). Verify four-seat placement (`main$place$1` single dispatch) on both backends.

## The views pass shades still tiles at quarter rate

The figure is the gallery's GPU frame on the Steam Machine (Vulkan on RADV,
AMD NAVI33, 1920×1080, highest quality, in-process authority) under the
16.7 ms bar, aiming at 13 ms.

**Where the time goes.** At the gallery spawn, settled, the queue is busy
19.2 ms a frame, so the frame is GPU-bound (CPU produce is about 6 ms). Of
that, `views` takes 7.9 ms, `views-filter` 2.3, `resolve` 2.2, `surface` 2.0,
`views-probes` 1.1 and everything else under 1 each. Every views lane runs the
same work for every pixel: the light walk, the material layers and the
reflection's share. Earlier switch readings on the RTX 4070 put lights,
materials and reflection at two to three milliseconds each of views' total, so
the pass costs what it shades for each pixel, not its fixed stage. A render
scale of 0.75 took the main view from 15.5 to 10.9 ms there.

**What was there.** A coarse rate existed (`viewsRate`, off in every tier).
The probe lookup decided it by walking visibility records serially for each
cell, which cost more than it saved even on the 4070, and the pixel
entry picked a cell's shading lane by lane index, so a wave still held its
idle lanes: at quarter rate 16 of 64 lanes shaded and the pass cost the same.

**The change.** The rate is decided per 8×8 tile in the views filter pass,
which already reads every pixel of the tile and its one-pixel ring for the
edge search (`passes/sdf-views-rate.hlsli`). Every lane tests its own pixel
and a share of the ring, in parallel; a tile qualifies when it and its ring
show one surface, its draw is unmoved, its material is no screen and no
narrow lobe, no ink edge is within reach, and every pixel reprojects onto a
receiver the preceding resolve marked smooth along both axes. A qualified tile
goes to its bin's quarter twin (`SdfWorldPackage.ShadeBinQuarter`). A quarter
group's 64 lanes shade four tiles, one sample a 2×2 cell each, so every lane
shades. The sample rotates through the cell with the jitter, the resolve
already accumulates samples by their history, and each tile shades at full
rate once a jitter period, staggered across tiles. Half-rate cells shade at
full rate, and unbinned views shade every pixel. The probe lookup's rate walk
and its four detail rows are deleted with `tileSize`.

**Why it pays on every backend.** The compaction happens before dispatch,
in the tile lists, so a group is dense at any wave size (wave32 or wave64 on
RADV, 32 on NVIDIA) and needs no wave intrinsic. The decision costs the
filter a few reads a lane in a pass that already loads the tile.

**Expected figure** (an inference from the switch readings, to be read):
if about half the gallery's tiles qualify, views falls from 7.9 to about
5 ms, the filter rises by a few tenths, and the frame falls from 19.2 to
about 16.5–17 ms. The rest toward 13 ms is step 4 above (motion in the sample
record, the resolve from 2.2 to about 0.7 ms) and the filter's own cost.

**Steps and their checks.**

1. *Read the decision and the quarter bins.* Check: `world.counters gpu
   pass sdf.world$views-bins` reads nonzero `no-program-quarter` or
   `program-quarter` tiles at the gallery spawn with `high`, and none after
   `world.views-rate 1`; captures of a still view from
   both sides at the spawn and in the painting room show no blockiness, crawl
   or lost glint.
2. *The reading.* `world.gpu-timing` before and after at the gallery spawn and
   over the gallery route, on the Steam Machine and the RTX 4070 (D3D12).
   Check: with a fraction *q* of tiles quarter-rated (from step 1's rows),
   views falls by at least half of *q* times its before figure (three quarters
   of a quarter tile's lanes are saved, less the decision's misses), and the
   filter rises by under 0.5 ms.
3. *Motion in the sample record* (step 4 above). Check: `resolve` under
   0.7 ms standing and moving.

## The filter and the resolve pay only for what they decide

After step 1, on the Steam Machine at the gallery spawn (partial readings):
`views` 6.25 ms, `views-filter` 2.57, `resolve` 2.27, `surface` 1.97, the
queue busy about 17.8 ms a frame against the 16.7 ms bar.

**Where the time goes**, read from the kernels:

- *The filter*, one 8×8 group a tile: the edge search's 16×16 apron tile (four
  record words and a camera ray an entry, the pair seeding, the per-pixel line
  search) in views whose programs read `edge.*`; the filter's 11×11 window
  (five record words and a ray an entry) and sixteen taps of nine group words a
  lane; the tile's light lists. Step 1's rate decision added about 0.3 ms by
  reading again what the group already held: every lane re-read the anchor's
  record and ray, its own pixel's record, which the stage had loaded, and up to
  two ring pixels' whole surface samples (eight words and a ray each), pixels
  the filter's window holds in group memory, and every lane went on testing
  after the anchor had already ruled the tile out. A view whose rate plan is
  rated but which does not decide on a frame (the first of an epoch, the editor
  grid, a debug view) left every tile qualified, so that frame shaded every
  tile at quarter rate.
- *The resolve*, one 8×8 group of output pixels: the 12×12 sample tile (the
  visibility record, colour, reactivity, a ray, and the glass tiles' words for
  every entry), the 3×3 gather, the nearest hit's previous point (step 4 above),
  the history and the stationary window. Step 1 added, for every pixel of every
  frame, eighteen more tile colours unpacked and converted to luma for the axis
  contrast, before anything said whether the pixel could be marked smooth at
  all. The glass words are loaded for every entry even in a view that reads no
  glass from the tile.

**Why the image crawls at quarter rate.** The smooth marks the filter decides
by are measured on the samples views shaded, and at quarter rate a 2×2 cell
holds one sample. A forward difference between neighbouring samples reads zero
inside a cell and two pixels' change across one, so a tile that measured smooth
at full rate measures twice as rough once it is quarter-rated, falls back to
full rate, measures smooth again, and so on. Neighbouring tiles refresh one
frame apart, so the oscillation couples across tile borders and does not
repeat with the jitter's period. Each flip changes one phase of the stationary
window by the difference between a quarter and a full sample, an eighth of the
local gradient: the 4-to-10-level crawl. The rotation of the sample through the
cell and the staggered refresh are each the same at a given phase in every
period, so neither crawls alone.

**The change.**

1. *One tile pass decides.* The filter's window carries each entry's identity
   and material when the tile decides, and the decision reads the anchor, the
   lane's own pixel and the ring from it. The tile's first lane tests the
   anchor's draw and material before the window's barrier, so the barrier
   publishes the anchor's verdict and every lane skips a tile it ruled out. A
   tile that does not decide qualifies nothing. *Check:* the filter's detail
   row `rate-tiles` reads the tiles that decided as steps and those the anchor
   kept open as texels, beside the bins' quarter rows.
2. *The resolve marks smooth only where it can.* The axis contrast is read only
   for a pixel that passed every other condition. The glass words are loaded
   only in a view that reads them. *Check:* RADV kernel statistics for
   `sdf-resolve` (registers, spills) before and after.
3. *A measure the rate does not move.* The contrast is half the central
   difference, the change between samples two pixels apart, which reads the
   same gradient at full and quarter rate, and a pixel marked smooth stays
   marked until its contrast passes half as much again as the mark asked
   (hysteresis on the history's marks). *Check:* with the camera held, the bins'
   quarter rows read the same count frame after frame once the scene is
   settled, and the presented burst shows no more crawl at `high` than at
   `views-rate 1`.

## The rate is decided before the filter runs

After step 2, on the Steam Machine at the gallery spawn (partial readings):
`views-filter` 2.59 ms, `resolve` 2.21, `views` 6.21, the queue busy about
17.8 ms. `rate-tiles` read 27,697 tiles deciding and 22,469 held open by their
anchor. Step 2 moved nothing measurable on RADV.

**Where the filter's time goes**, read from `sdf-world-views-filter.comp.hlsl`,
one 8×8 group a tile, a quarter tile paying exactly what a full one pays:

- *The edge search* (views whose programs read `edge.*`, the gallery's ink):
  256 apron entries of five record words and a camera ray, four a lane; the
  seeding, eight pair tests a lane, each with the clearance's two rays; the
  line search where a seed was marked. A quarter tile needs none of it, since
  it qualifies only with no edge in reach, but the search ran to find that out.
- *The window*: 121 entries, two a lane, of seven record words, nine with the
  rate's identity and material; sixteen taps a lane.
- *The rate*: the anchor's record, draw and material on one lane, then each
  lane's own reprojection and ring share.
- *The light lists*: every lit pixel's point into the tile's boxes, then the
  cluster join, whose cost follows the lights, not the pixels.
- *The record*: four words a hit pixel. Views reads a quarter tile's record at
  its sixteen sampled pixels only (`sdf-pixel-entry.hlsli`).

**What moves ahead, and where.** The decision has two parts. What one tile's
own pixels say (one surface with the anchor, the anchor's draw unmoved and its
material no screen and no narrow lobe, every pixel reprojecting onto a receiver
the preceding resolve marked smooth) is known when the surface pass writes the
records, and its 16×16 group holds four whole tiles: it writes one *survey*
word a tile (`sdfViewsRateTiles`). What the ring and the edge search said needs
the neighbouring tiles, which another group writes, so no earlier pass sees
it; but the edge search's reach (`SDF_EDGE_REACH`, four pixels) lies inside
the eight neighbouring tiles, so the filter replaces both with their surveys:
a tile qualifies when its own survey holds both parts and each neighbour's
says one surface with the same identity and material, an anchor normal within
seven degrees of this one's and an anchor point on its tangent plane. Every
pixel of the 24×24 block then faces within 11.5° of its own anchor, so two
neighbours turn by at most 30°, the least turn that seeds a crease; one
identity and material seed no object or material edge; and no pixel misses, so
no occlusion against the sky. The one seed the surveys do not exclude outright
is a draw folded back over itself, whose far layer would have to lie within a
footprint of the near layer's tangent plane while clearing it by more than the
1.25 footprints an occlusion seed needs. It is stricter than the ring: a tile
beside one holding an edge stays at full rate.
The filter's first lane reads the nine survey words and anchors, one barrier
publishes the verdict, and a quarter tile then skips the edge search, taps and
writes its record only at its sixteen sampled pixels, and puts only those
points in its light boxes. No pass and no full-screen read is added; the
filter's window no longer carries identity or material.

**Invariants.** An undecided frame is full rate everywhere: the filter reads
a survey only when `sdfViewsRateOpens` holds, which the surface pass's write
shares (`sdfViewsRateDecides`, one condition of the pass block). A quarter
tile's sampled pixel is the one views shades: one function
(`sdfShadeQuarterSample`) names it for both. A quarter tile's record holds
`SdfViewsEdgesNone`, which is what the search would have written there.

**Steps and their checks.**

1. *Read the survey and the decision.* Check: `world.counters gpu pass
   sdf.world$views-filter` row `rate-tiles` reads the tiles that decided as
   steps and those whose own survey qualified as texels; `views-bins` quarter
   rows read those that also passed their neighbours, and none after
   `world.views-rate 1`. RADV kernel statistics for
   `sdf-world-views-filter` and `sdf-world-surface` before and after.
2. *The reading.* `world.gpu-timing` at the gallery spawn on RADV and D3D12.
   Check: `views-filter` falls by about the quarter share of the edge search
   and taps, `surface` rises by under 0.1 ms.
3. *Sixteen lanes a tile.* Pack a quarter tile's filter four tiles a group as
   views does, behind a scatter before the filter, so its taps cost a quarter
   on every wave size. Blocked on the light lists, which one tile's 64 lanes
   build together (`sdfViewsTileLights`); they need a sub-tile form first.

**The resolve, weighed.** Motion in the sample record (open step 4) removes
`sdfPreviousPoint` and the draw's pose comparison from every output pixel,
about the same share of `resolve` as this step takes of the filter, but it
writes a per-pixel motion word from the surface pass that every reader of
the record must agree on. It is not cheaper to take first; it is the next
frame step after this one.

## The resolve reads the one survey

The figure is `resolve` at the gallery spawn, settled: about 3.0 ms on the
RTX 2060 (1920×1080, D3D12, a 75 % grid), 1.7 / 1.3 ms on the RTX 4070
(2560×1440, D3D12 / Vulkan) and 2.21 ms on the Steam Machine. Of the steps
above, the resolve's are built: the axis contrast is read only for a pixel
that passed the box, one receiver over its 3x3 and a complete or gathered
history; it is half the central difference, held by the history's marks
(`SdfResolveSmoothHold`); and the sample tile's glass words load only in a
view that reads them. Step 1's one tile pass is superseded by the survey
(above).

**Where the time goes**, read from `sdf-resolve.comp.hlsl`, one 8×8 group of
output pixels:

- *The tile*, 144 entries a group, about 2.3 a lane, each the record's
  distance, identity and normal, the colour, the reactivity, a camera ray and
  the glass tiles' words. At a 75 % grid the group's reads span 10 or 11
  samples a side under the frame's jitter, not 12, and a view without the
  temporal path reads no tangent plane or reactivity.
- *The motion*, for every output pixel: the nearest hit's record again, its
  draw's mesh record and `sdfMeshDrawUnmoved` (the draw's flags, both pose
  sets, its slot's rows), about thirty loads a pixel, though the surface
  pass's survey already asked the same of each tile's anchor. A footprint the
  receiver check rejected asks it again of each of its nine taps.
- *The glass window*, in a view with glass: three group barriers a group,
  whether or not any of its pixels is near glass.

**The change.**

1. *The survey says what did not move.* The survey word carries a third bit,
   `SdfViewsRateUnmoved`: the anchor's draw has not moved
   (`frame/sdf-view-tiles.hlsli` holds the word's bits, the tile grid and the
   condition every reader shares). With `SdfViewsRateSurface` it says every
   pixel of the tile shows that one unmoved draw. The anchor already asked
   `sdfMeshDrawUnmoved`; a screen material now asks it too.
2. *The resolve reads it.* The rated fragment (`WithRate`) binds the rate
   tiles to the resolve, whose recorder writes `viewsRate.zw` as the surface
   pass's does. A group loads the survey words of the three by three render
   tiles under its sample tile; a hit sample in a tile marked one unmoved
   surface stood where it stands, so its pixel's motion is the camera's
   alone and `sdfPreviousPoint` is not called. The still-footprint test reads
   each tap's identity from the tile and skips the draw of a tap so marked.
3. *The tile holds what the group reads.* Its bounds are the union of what
   each path reads for the group's first and last pixel under this frame's
   jitter (`sdfResolveTileBounds`), widened by `SdfResolveTileSlack` against
   rounding; an axis whose reads would pass 12 keeps the fixed tile. The
   tangent plane and reactivity load only in a temporal dispatch.
4. *A group near no glass claims nothing.* The window's reset rides the tile's
   barrier, and a group whose pixels are near no glass skips the claim and its
   barrier: one barrier where there were three.

**Invariants.** The resolve reads a survey word only on a frame whose surface
pass wrote it: both test `sdfViewsRateDecides` on pass blocks written from
the one frame writer and the one temporal history of the frame
(`SdfWorldPasses.TemporalOf`), and the resolve recorder writes the rate's
extent exactly where its fragment binds the rate tiles, as the pass recorder
does. A tile marked one unmoved surface answers what `sdfPreviousPoint`
answers for each of its hits: every such pixel resolved its hit in the surface
pass against the frame's tables, and shows the anchor's draw, which
`sdfMeshDrawUnmoved` found unmoved in those tables. The tile holds every
position a pixel reads: each path's position is monotone in the pixel, and the
bounds take the first and last pixel's less and more the slack, far past a
position's rounding. The image does not change.

**What is left.** A tile the survey leaves unmarked (an edge, two surfaces,
a moving draw) and a view without a rate (medium, low) still pay the motion
per pixel; motion in the sample record (open step 4) removes it there. The
anchor and the resolve both ask a draw whether it moved, a per-draw answer
asked per tile and per pixel; one moved bit a draw a frame, written behind
the pose door (the architecture's item 2), would answer it once for both.

**Checks.**

1. `world.gpu-timing` `resolve`, `views-filter` and the GPU total at the
   gallery spawn, settled, before and after, on the RTX 2060 (1920×1080, D3D12
   and Vulkan) under the quiet lease: `resolve` falls; `surface` moves under
   0.05 ms.
2. A settled still capture of the resolve's output at one pose, before and
   after: equal.
3. The gallery-quick route in motion: no new crawl or ghosting.
4. RADV kernel statistics for `sdf-resolve` before and after: registers and
   group memory, no spill.

## The frame's architecture, what is left

The rules [the rendering register](../decisions/rendering.md#the-pipeline-foundation)
sets for a frame that costs what changed. In the order that moves the bars
most for the least risk, each with its check:

1. **The Vulkan defects.** The device's pipeline caches already live in the
   device cache root, and a cache write never makes a creation wait. Two are
   left:
   - *The capture's CPU route.* An HDR display on Vulkan, and a device that
     refuses the shared-texture import, still pay the frame thread three passes
     over a desktop capture. A lane of the capture's own (`JobLane`) copies each
     frame into a buffer the capture owns and finds the runs of words that
     differ from the frame before (`GpuUploadRuns.AddDifferences`); the frame
     thread hands the region the runs alone (`GpuRegion.WriteRuns`). Runs are
     applied only to a region that holds the frame they were found against: the
     converter says whether its region holds the last pixels handed to it, and
     the capture posts its next unit only once the frame it collected was
     written. *Check:* a desktop that changed a caret costs the frame thread a
     caret.
   - *The record fork.* Not diagnosed. A window read Record at 8 to 9 ms in
     motion on Vulkan against Direct3D 12's 3 to 4, inside
     `RenderGraphRuntime.RecordWave`'s fork. It needs a frame-thread trace of
     a settled Vulkan route (`puck host samples --focus RecordWave --depth 5`)
     on a warm mesh store. For the trace to weigh: every image transition a
     recording makes takes a gate the whole recorder shares
     (`VulkanGpuRecorder.BeginBarriers` and the batch lookup beside it) on
     every thread of the fork, where a batch kept with its command buffer's
     recording would take none. *Check:* the trace names the cause, and Record
     is read again on both backends in motion after its fix.
2. **The main view in motion.** The resolve's previous point read from the
   sample record (step 4) behind one door that every pose write passes, the
   shadow classification, and the world-space probe cache (step 5). A moved
   bit that reads unmoved for a draw that moved would keep a stale window on a
   moving body, so it is trusted only behind that door. *Check:*
   `world.gpu-timing` turning at the stage (`player.signal gamepad.rightStick
   0.03 0` holds a slow turn) and over the route.
3. **Cadence by motion for secondary views.** A view's rate comes from what
   moves in it, its camera's measured motion across its image and the fastest
   content its world reports, under the perceptible step
   (`SdfUpdateRateTiers.PerceptibleStepPixels`). *Check:* `world.rates` reads the
   garden window at the slowest tier with the viewer standing and at the
   parallax's tier walking past it; a presented burst shows no step over the
   perceptible bound.
4. **Pooled working storage for secondary views.** A secondary view owns its
   published image and its history; its working storage (visibility and probe
   records, filter and glass scratch) is leased by extent octave from one pool
   a device for the frames it renders, through `GpuImageLeases`, so a window's
   growth stops installing a graph beside the old one on the frame thread
   (`ShaderPipelineRenderNode.InstallPending`). *Check:* `host.memory families 0`
   reads the `session` family near its published images, and no
   `InstallPending` sample on the route's frame thread.
5. **The motion kernel (programmed slots).** A transform slot has one writer,
   fixed at registration: the host for a still or simulated slot, and for
   authored presentation motion that reads only time, state cells and
   constants a GPU kernel that interprets the compiled motion program's rows,
   writing each slot's current and previous transform before selection, with a
   swept box from its program for culling and the shadows. Picking evaluates
   one slot on the CPU on demand; nothing in simulation reads a programmed
   pose. *Check:* `sdf.transforms.packed-rows` over `sdf.creations.packs` falls
   to the simulated slots at the spawn, and a presented burst at the meadow
   shows the blades moving as before.
6. **The view atlas.** The views of one residency due in a frame are packed
   into rects of one atlas at their earned extents, and each pass kind
   dispatches once over it, a tile naming its view, so recording costs a
   residency, not a view. *Check:* `render.record.jobs` over
   `render.record.frames` does not move when a second painting of one world
   comes into sight.
7. **The pipeline with its latch.** Capture frame N+1 on the frame thread while
   frame N's recordings run on the pool, double-buffering what a capture
   writes and a recording reads by the frame's parity (`SdfFrame.Writer`; the
   graph host's placements, footprints and roots; the package's resolved
   views; the composition's transform table, which `SdfFrame.Writer.CopyFrom`
   borrows by reference today), and late-latch the camera from the latest look
   input just before `RenderGraphRuntime.RenderWaves` submits. A recording reads
   only its own parity's buffers. Look latency stays one frame; world state
   becomes two. *Check:* `host.frames` produce falls to the larger of capture
   plus pack and prepare plus record, rather than their sum.

For all of them, a view's image comes from one camera and one frame of its
residency whatever storage it shares; the lease a view holds from its
recording to its submission's retirement is the door.

## Reconstruction

The temporal history is split into double-buffered motion-following metadata (`HistorySurfaceWords`, 3 words/px) and one retained eight-phase colour window (`HistoryWindowWords`, updated in place for stationary pixels and restarted on motion), with air written once per render sample (`SdfWorldPackage.SampleAir`). Moving per-pixel motion into the surface sample record (step 4 above) removes the remaining mesh-table reprojection walks in `resolve`.

## Options weighed

- **One world-space probe cache per residency** (step 5) beats per-view screen-space probe histories (~15 MiB per lookup, two lookups per view, plus nested views) because every view of one world queries the same probe volume.
- **Octave sub-rect allocation for windows** beats coarser octave steps (`RenderGraphExtent.StepsPerOctave`), which over-render pixels by up to 2× just past a step.
- **Fused views-and-filter kernel** was measured slower due to lost occupancy across program-specialized jobs and is not pursued.

---

[Plans](README.md) · [Rendering](rendering.md) · [Open items](open-items.md#the-gallerys-per-pixel-cost-and-its-leads)
