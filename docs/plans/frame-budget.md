# The GPU frame's budget

Target on the RTX 4070 at 2560×1440: keep the per-pixel pipeline well inside the 16.7 ms frame bar and under 1,000 MiB of per-pixel screen storage.

The views chain is the largest GPU cost on every machine (probes, glass and views lead the gallery's timings on the Steam Machine). The structural answer, not shaving: views-probes at a lower rate or resolution, reused while their inputs stand, and a moved-only frame shading only the tiles its moved draws cover. [The per-pixel section](open-items.md#the-gallerys-per-pixel-cost-and-its-leads) holds the leads.

## Open steps

0. **A program tile costs what its program adds.** At the waystation's lantern view on the Steam Machine (Vulkan,
   1920×1080, high) the program path cost about 4.8 of `views`' 9.5 ms (`world.shade layers` against `programs`),
   with three quarters of the tiles on it. The cause was the boot unit, which held every program as an arm of one
   kernel at 256 registers and four waves a SIMD where each program alone takes 168 and six; it now stands in only
   until each program's own unit replaces it (`SdfWorldResidency.FollowStandIns`). Settled and quiet on that device,
   the program path now costs about 3.2 ms (`views` 8.5 ms against 5.3 with `world.shade layers`). What is left: read
   it on the gallery and on Direct3D 12, and attribute the program path's cost to its programs' own operations.
   *Check:* the program path at `waystation-lantern` costs no more than the operations its programs add, and the
   gallery's spawn reads its programs' units at the plain kernel's occupancy (`world.shaders.status`).
1. **Windows allocate by octave:** one item with [the frame's architecture](#the-frames-architecture-what-is-left)'s
   item 4, which holds its design and check.
2. **A prefiltered environment, if its share is the environment's.** The environment node writes the reflected sky, its panels included, at a few roughness levels, and views takes one lookup. Read first what `SDF_VIEWS_OMIT_REFLECTION` removes, since the switch also compiles out the slots' reflection read (`sdfViewsReflectionShare`) and the lobe's directional albedo. At the waystation (RTX 4070, Direct3D 12, 1920×1080, views 5.14 ms) it removes 1.45 ms. Neither the panel loop of `worldEnvironmentReflection` nor the slots' share and radiance reads, each compiled out alone, removes any measurable time, so what is left is the map's read, the programmed roughness (`sdfMaterialGloss`), the lobe's albedo, or the registers the whole term holds live. The planes are a second output of the reduction pass (`sdf-sky-environment-reduce`), bound as a World table beside the map; a sky that authors panels keeps the exact panel loop for a mirror. *Check:* `SDF_VIEWS_OMIT_REFLECTION` removes under 0.4 ms.
3. **A heavy sample walked by a wave, not a lane.** A bake window's time is at least its heaviest sample's walk run by one lane, and on the official world's heaviest field (8,152 masked instructions) a searched row is one lane's serial pass through those instructions at every tap: on the RTX 4070 (Direct3D 12, a cold store) its windows of 1,093 to 39,303 rows ran 100 to 141 ms each, whatever their rows, each a hitch on the queue the frame waits behind. Spread one sample's walk across a wave's lanes (the instances divided among them and their distances reduced) where its instructions pass the knee's share, so a heavy sample costs its instructions over the wave's width. *Check:* no bake job past the frame allowance by more than its floor at the official world's cold bake on Direct3D 12 and RADV.
4. **Read the cost of draw motion.** Compare motion words for a moving camera crossing a thinning band, a bent draw carried by a moving pose, and a held motion view. Read `surface` including its draw-thinning dispatch, `resolve` standing and moving, and the upload's pose step. *Check:* identical motion words on both backends, `resolve` under 0.7 ms standing and moving, and `surface` no higher than before the motion plane.
5. **One probe cache per residency:** replace per-view probe histories with one world-space hashed cache shared across views of a residency. At the current four-pixel cell an allocation is 17 words a cell (`SdfWorldPackage.ViewsProbeHistoryWords`), about 15 MB at 2560×1440, so a view's two lookups hold about 60 MB in their two allocations each, and a nested view a share of that. *Check:* no view holds a probe history; rated nested views gather only newly entered cells.
6. **Packed integer mesh target.** Pack the mesh visibility target while preserving its full draw and triangle identity and both distances. The pyramid, occlusion and reflection readers must recover the exact binary32 forward distance the fragment stored. With a near plane of `0.1f`, forward distances `0x4121ee49` and `0x4121ee4a` both project to `0x3c21e2ed` in D32, so the attachment loses a distinction the readers use. The target keeps as many words as the lossless representation needs. *Check:* compare the recovered distances, visibility identity and pyramid output bit for bit, then read `surface` and `pyramid` GPU time with AO and stills preserved.
7. **Verify slot limits and built timings:** read `world.gpu-timing` in a quiet window for `surface` (<1.2 ms), `views-probes` (<0.8 ms), `views-reflections` (<0.5 ms), `resolve`, glass pool counters (`slots`, `slots-claimed`, `tiles-unslotted`), and `sdf.world$views-probes` `lights-rounded` / `groups-without-extras` (grow `SdfViewsProbeListedLights` or the extra-slot pool if either is non-zero). Verify four-seat placement (`main$place$1` single dispatch) on both backends.
8. **Measure the compiled untiled walk.** At or below `SdfViewLights.UntiledLights` the binned units walk one selection word per side. The waystation's earlier measurement with tile reads disabled saved 0.47 ms (4.79 against 5.27 ms on the RTX 4070). Compare the compiled walk there, check a screen face taking the table across the threshold in both directions, and check the lights lab's 512-lamp avenue keeps its tiles.
9. **The frame's kernels are register-bound: read `puck kernel-statistics` before a kernel's time.** On RADV a kernel runs as many waves a SIMD as its register count leaves room for, and shortening live ranges with the output unchanged took the composite from 168 to 96 registers and the resolve from 128 to 80, a quarter off each pass; the views pass's time does not follow any one term compiled out of it for the same reason. The probe lookup holds 128 registers and eight waves with its gather in a kernel of its own (168 and six), a fifth off `views-probes`. Still at the maximum of 256 registers and four waves: every glass shading kernel (their far-layer loop holds a second layer's state: a second kernel for tiles of more than one layer, sorted by the tiles pass, takes the `magicFilm` unit to 168). The binned cel units now carry a masked mix and two addresses through the walk. Check the active units against the former 168 registers on RADV. Check that every kernel a settled frame runs reads 128 registers or fewer in `kernel-statistics` and `world.shaders.status`.
10. **The light walk at night.** At the gallery's arcade at night the views pass is the walk: three or four lights reach a pixel, most of them screen faces, and with the lights compiled out (`SDF_VIEWS_OMIT_LIGHTS`) views falls to a third. Of the walk, the analytic occluders' shadow toward each light (`sdfOccludersShadow`, once a light a pixel) and the traced lights' probe share search are over a third between them. A binned tile's near and far lanes now walk the tile's one pool run in a single visit, which took 0.3 ms off views there. Measure the shared ranks and slot restarts alongside the sum of views, views-filter and views-probes. Tiling by the selection's count rather than the light table's leaves that view untiled: the filter pass then builds no lists and saves a third, but every pixel walks its whole selection and views costs nearly half again, so an untiled view needs the occluders' shadows and probe shares resolved once a tile, as a tiled one has them, before the threshold can move. *Check:* the arcade at night shades views in two thirds of its present time with the filter's gain kept, and the entrance at noon no slower.
11. **A tier's bake holds the queue while walking.** Walking the gallery bakes tiers of its lattice bays and fans again and again (`bake-begun why=finer` and `why=coarser`), each a job of one lattice of the heaviest field whose GPU time is the one sample's walk whatever its samples: these jobs are the route's remaining frames past two periods, in a warm loop as in a cold one. Step 3 is the structural answer. Beside it, a tier is no longer asked when a coarser rung of its geometry meshes alike ([the ruling](../decisions/residency.md#one-selector-passive-by-default-explicit-by-choice), "A tier that changes nothing is not a rung"): the Steam Machine's Ambertide logs showed a shore piece's tier-3 and tier-2 bakes running the same lattice, refinement and contour (same dims, factor, measured cells and points), each a store key of its own. Still to read on a two-loop route: what the warm loop's `bake-begun` lines are once `sdf.mesh-cache.ladders-merged` and `rungs-equal` count the merged tiers, and which of them are a first visit's (an arrival a flood adds again, a body at a pose no loop drew). Two readings stay open with it. Whether a starved bake leaves the mesh pass drawing more than the demand asks is unverified: `world.residency` prints `spare-bytes=<spare>B/<named>B` (what the groups drawn finer than their demand would give back, against what the draws name) beside `tier<N>=` triangles, so a route's chapters show whether the pass's growth follows the spare bytes or the owed tiers. And what holds the RTX 2060's and the Steam Machine's groups is now named by stage: `world.residency`'s `waits=[search,admission,dispatch,flying,working]` counts the groups still baking at each with the oldest's age, beside the refinement queue's depth; a group standing at `admission` behind `refinements=[waiting:N,...]` waits on the refinement door, since no group is admitted while a refinement waits for room (`SdfMeshPathBake.TakeUnderGate`); whether the merged tiers took the 0.34 to 2.06 GB refinements that held that door is the reading to take. *Check:* a warm `gallery-quick` loop on the Steam Machine starts no bake job past the frame allowance, and a warm Ambertide loop begins no `why=finer` bake of a group whose tier an earlier loop baked.
12. **A checkout World's first forty seconds cost three to four times as much CPU.** With the mesh store warm the World settles in seconds, so `puck benchmark` arms its route on a process a few seconds old, and every part of the frame thread and the step thread alike (record, capture, pump, the tick's rules) reads three to four times its later cost for about forty seconds, then recovers. The same route armed with `--at 4800` reads as a long-settled run does. The cause is unverified: the uniform slowdown across unrelated parts points at the runtime compiling tier by tier in a source build, which a player install's precompiled image may not show. Two things follow. Read the cause (a sampled trace of the first minute, and the same route on a player install), and fix it if a player's first minute pays it. Until then a first loop is compared only between runs armed at the same tick: pass `--at`, or have the benchmark hold its route until the host's work has stood level. *Check:* a `gallery-quick` first loop armed four seconds after boot reads within a tenth of one armed at tick 4800.
13. **The Steam Machine holds its period by its grid; every pass gain now buys pixels.** Its preset runs dynamic resolution beneath the 0.87 ceiling, and the gallery route's median is the period in every chapter with a few frames in a hundred past it. The grid falls to 62.5% at the board-game stations and to about 60% facing the level-3 mirror, whose one nested view takes 5.7 ms at the fixed grid (its mesh pass 1.7 ms, which no grid shrinks) and now follows the frame's share. The mirror is not over-rendered: it holds exactly the 780 by 810 display pixels its glass covers, about three tenths of the main view's pixels for about half its GPU time, and the difference is geometry (its mesh pass 1.4 to 1.8 ms looking down the atrium, where the main view facing the wall draws 0.6). Forcing every mesh to level 4 takes 1.1 ms off that view and level 8 takes 1.3, which bounds what a deeper level chain could give at a visible cost; choosing levels for the pixels a view kept below its ceiling moved nothing, since a level's error steps by more than the grid's share. What is left for a view of that size is the planned atlas (a pass kind dispatching once over every view) and a level chain with closer steps. A verdict at the fixed grid is taken with `world.render-scale auto off`, and a benchmark chapter records `world.render-scale` at both ends. *Check:* the route's chapters end at the ceiling.
14. **A fast day holds a still view at full shading rate.** With the gallery's day at three hours rather than 24 minutes (the debug world's length, and the gallery's before its seven-hour day), the night arcade's views pass read 3.47 ms against 5.45 ms at the fixed grid, its filter 0.3 ms less, and the route's frames past the period fell from 68 to 31 in a hundred, while the walking chapters' passes did not move. The arcade chapter mostly stands, so the reading is a still view's tiles holding; why a turning sun kept them shading is unverified. A tile now shades for a turning sun only where a pixel's light changes past `lightChange` between two samples of one phase, which `views-bins`' `rate-gathering` row counts: compare it under both day lengths at the same `lightChange`. *Check:* standing at the night arcade with the day set to 24 minutes, views reads within a tenth of its three-hour figure.
15. **A shadow layer is redrawn whole when its light turns.** Under a 24-minute day the sun turns 0.25 degrees a second and each sun-lit layer's tolerance is about 0.28 degrees, so every layer redraws whole about once a second, 4.5 to 8.9 million triangles each; the companion's point light holds a tolerance of one texel over a 40 m reach and redraws three to four times as often. The tolerance assumes a caster as tall as the layer's reach: measure the tallest caster the light box holds. A layer already draws each mesh's coarsest level that fits a texel, and the level chain stops at millions of triangles because each level carries a normal bound a depth layer has no use for: add position-bounded levels only the layers select. That was built on a branch and is not landed: a whole redraw fell from 6.6 to 8.8 million triangles to 1.5 to 3.7 million and the route's shadow uploads by 0.18 to 0.27 ms a frame, but the cold gallery bake rose from 369 to 498 s, and under a low sun the entrance canopy leaked light onto the forecourt, which the tip does not; find the leak (a plate thinner than a level's error closes to a card) and derive the levels without a third more bake before it returns. Under a 24-minute day, scrolling a layer on a cell crossing and restoring static depth under a moving body measured neutral, since turns, not steps, were the cost; under the seven-hour day cell crossings lead (36 a loop for the near layer against 2 turns), and measured again there it saved 0.04 to 0.13 ms a frame, within the run-to-run spread, so it is not landed either. Neither branch moved the cost because triangles are not it: the route draws about a quarter of a million shadow triangles a frame. `world.residency`'s shadows line reads the time by step (`gpu-steps`), and walking the board-game stations an upload that draws shadows spends 1.39 ms: 0.24 selecting casters, 0.41 in the depth layer's raster, 0.34 in the exit layer's, 0.34 reducing block bounds and 0.05 on the optical layer, over about two drawings an upload. The cost is each drawing's fixed work (a selection over every draw, two raster passes with their clears, a block reduction), so the lever is fewer drawings: a rectangle for a moving body that is not redrawn every upload on the far and companion layers, and one selection serving a frame's rectangles. The turn tolerance also hides a defect: the light boxes span about 100 m along the light where the near and second layers assume a caster no taller than 16 and 40 m (the turn law in `SdfWorldShadows`' entries), so a tall caster's shadow may lag several texels before a turn redraws it. *Check:* `upload/world/shadows` under half its present mean on the route at the fixed grid, with matched captures of a hard shadow edge.
16. **The other worlds cost what the gallery costs, and the highland hitches besides.** At the fixed grid on the Steam Machine the waystation's route holds its period once warm with little to spare (the main view 11 to 14.5 ms: views 3.4 to 4.5, surface 1.5 to 2.0, the wet ground's reflections 1.3 to 1.8), and the highland's misses a quarter of its frames (the main view 11.6 to 15.9 ms: views 2.9 to 4.7, surface 2.3 to 2.8, the terrain's mesh pass 1.5 to 2.8, shadows about 1). The highland's first walk also holds the frame thread for hundreds of milliseconds: its log names mesh pack steps of 200 to 470 ms, one re-recording 43,762 draw records, and 399 tier bakes begun over the route; which of those lines fall inside the route and which at boot is not yet read. *Check:* the highland's first loop has no interval past two periods, and both routes end at the ceiling under the preset.

## The views pass holds the tiles whose inputs stand

The [rate decision](../decisions/rendering.md#a-tile-whose-inputs-stand-shades-one-frame-in-four)
and [work rows](../rendering/sdf/handbook/frame-rendering.md#temporal-reconstruction)
are built and unmeasured: no World has run them. Judge the
[campaign goal](wave.md#this-session-the-performance-campaign) in matched
settled and moving windows, with the same scale and topology.

1. *Check the decision.* Read `world.counters gpu pass sdf.world$views-bins`
   standing still at the gallery's four route chapters, Ambertide's army,
   Undermoon's works and Lanternfray's brawl. The rows from `rate-held` on sum
   to the view's tiles, and `no-program` and `program` to the rows from
   `rate-turn` on. With a share *p* of the tiles free of causes, `rate-held`
   reads three quarters of *p* and `rate-turn` a quarter. Every row but the
   two bins' reads zero after `world.views-rate 1`. A cause row that stays
   high on a still view names the input to look at: `rate-gathering` is light
   that keeps changing past `lightChange`, `rate-timed` a program that reads
   the clock, `rate-changing` a screen.
2. *Check the cost.* `views` and `views-filter` each fall by the held share,
   and `views-bins` reads what it read before the survey. The night arcade's
   east end is the forcing figure: the three passes summed 9.0 ms on the RTX
   4070 at 2560×1440 with nothing held, and are to read under half of that
   with *p* past 0.85. `surface` against `world.views-rate 1`, same World and
   window, is to stay within 0.1 ms.
3. *Check the picture.* Compare presented bursts on Direct3D 12 and Vulkan at
   the same places against `world.views-rate 1`: the settled frames are to be
   equal. Then the changes a held tile meets late: a lamp switched in a still
   room (one frame in which a quarter of the held tiles lead the rest), a
   body's shadow walking onto still ground, a frosted pane and a pane that
   refracts far, and a silhouette against the sky in held tiles.
4. *The survey on RADV.* `puck kernel-statistics --kernel sdf-world-surface`:
   no spill, and registers no higher than at `interval` 1. The survey's tail
   runs one barrier where the occlusion or shadows fenced and two only where
   neither ran one.
5. *Check the filter where every tile shades.* Take it under
   `world.views-rate 1` and first match the two bin counts. At the gallery
   spawn on the RTX 4070 at 2560×1440, look for `views-filter` plus
   `views-bins` below 1.6 ms. Compare the sum including `surface` and `views`
   too. Include `views-probes` when judging the dimmest-face lookup. Use the
   same settled camera and day, then repeat in motion and in the mirror.
   Compare the light lists, shares, packed ink, filtered shadows and tint by
   tile on both backends. Include ties at creases, portal cuts, glass, pool
   exhaustion and the night arcade. Read the
   [work rows](../rendering/sdf/handbook/frame-rendering.md#temporal-reconstruction)
   and check the live units' registers, spills and group memory. The compact
   layout (16 lanes a tile, four tiles a group) has no kernel since the
   quarter filter went: its code stands behind `SDF_VIEWS_QUARTER` in the
   filter's and the light lists' headers, which nothing defines, and names a
   sample placement and a group width that no longer exist
   (`sdfShadeQuarterSample`, `SDF_SHADE_QUARTER_TILES`). Give it a kernel
   under its own name if the sub-tile light lists want it, and compare
   16 lanes with 64 over the same sixteen points, including partial groups on
   both wave sizes; delete the branches otherwise.
6. *Attribute the surface pass at the stations.* Separate ambient taps,
   shadow classification, blocker search, filtering and record writes on
   one settled view. Match `ambient-jobs`, `shadow-jobs`, `opaque-filter`
   and `optical-filter`. Read the blocker taps per filtered job and
   the weighted texels per job in each filter row. Check the spawn below
   2.2 ms on the RTX 4070 and compare the same chapters against the
   single-queue baseline on Turing and RADV. Compare the
   visibility, coverage and transmitted colour before the window. Include
   contact shadows, cascade crossings, moving light, odd image sizes and
   a pyramid with missing levels. Check the time of the pyramid writer
   alongside the surface reader.

What a held tile still reads late, each to be closed at its cause:

- **A change of light that starts inside held tiles is met on their turns,**
  up to five frames later while the blocks stand and nine across a shift, and
  for one frame the tiles on their turn show it before the rest. From there
  the tiles beside a changing one shade, so the change is followed while it
  crosses no more than 8 render pixels a frame; a faster one (a fast body's
  shadow, or its image in a mirror or through a portal) leads into held tiles
  and shows there a turn late. The exact answer names each input: a bit a
  changed light sets in each cluster it reaches, and a bit in an opening's
  screen record on a frame its source view rendered a change, both read as
  causes before any tile shades. Until then the tiles a change may cross in a
  frame could be an authored reach about a gathering tile; the bins pass
  already reads three tiles about each.
- **Light that drifts by less than `lightChange` between two samples of one
  phase** is compared across four periods in a held tile and one in a shaded
  one, so a drift a shaded tile follows without a restart can restart a held
  one. If `rate-gathering` shows tiles cycling on a still view, let a held
  tile that finds a change within the interval's share of the bound shade
  every frame for a period without dropping its window.
- **Glass that refracts further than 24 render pixels** reads lit samples of
  a tile that may hold, at the phase of its last shading. The glass shade
  would mark each tile its taps touch in the rate tiles, and the next survey
  read the mark as `rate-glass`.
- **A screen always shades** (`rate-changing`), whether or not its image
  changed, until the screen table carries an image revision the survey can
  compare. Skinned and displaced draws always read as moved.
- **A program's reads of a contact, a footprint, an instance slot or a paint's
  coverage** are met as a change of light is. The pass block carries both
  values only of the clock and the world's lanes.
- **A program that reads a world lane always shades in a frame without a mesh
  bend** wherever the lane is not zero (`rate-timed`): the host carries the
  preceding lanes and clock only for a bend (`SdfWorldPasses.TemporalOf`),
  since a clock in the retained view would stop a still view from standing.
  Carry the lanes whenever an admitted program reads one, which stands a view
  exactly while they hold.

Sharing a glossy surface's diffuse across a cell is ruled out with the cell:
under whole-tile turns a lobe forces nothing at rest, and the wet waystation's
tiles hold like any other while nothing they read moves (a program that reads
the clock for the rain's ripples counts in `rate-timed`). What a wet scene
costs while its tiles shade is still open:

- *The probes' diffuse under a wet program.* At the waystation (RTX 4070, Direct3D 12, 1920×1080) the light walk
  (2.8 ms) is not the smooth part of views. The wet cobbles' `celPaint` light phase bands diffuse and
  highlight with one `celBand` over the same visibility, the rain's ripples move the shading normal, and one walk
  already shares each light's reach, probe and cascade visibility between the diffuse and the lobe, so a second
  diffuse walk at another rate would repeat most of its cost. What can be shared across pixels is the probes' diffuse
  (about 1.5 ms of views): a directional irradiance payload the probe records already hold, evaluated with each pixel's
  own shading normal, reused only between taps of one receiver, material and tangent plane, and only where the
  lighting signal itself passes its own smoothness test, falling back to a full evaluation elsewhere. Material
  response, compose, local adaptation and ink stay per pixel. *Check:* the waystation's views falls by at least 0.8 ms
  in motion, and a capture series of its wet cobbles from both sides, with a moving shadow and camera, shows no lost
  glint or crawl.

## A held tile in motion

A moving view holds nothing: every tile counts in `rate-view`, and views and
its filter cost what they cost at `interval` 1. Holding through motion is
designed and not built, because every product views writes for a sample is
read by place, and a held tile's are those of whatever stood there when it
last shaded. What the build needs, in order:

1. **The survey reprojects.** Under a moved view each hit lane projects its
   point into the preceding view and reads the history there, as the resolve
   does: the receiver must match, and its mark must say the pixel is mature
   and inside the bounds below. A lane that misses is a cause, since the sky
   reads the lit image's coverage by place.
2. **The resolve takes a held sample as absent.** A held tap weighs nothing in
   the gather, the clip box or the reactivity. A pixel with no shaded tap
   shows its reprojected history unclipped, keeps its weight and its mark, and
   writes its transport as a sample word of its nearest tap's distance
   (`sdfTransportSampleWord`), which the composite turns into air: views' air
   for a held sample is as misplaced as its colour, and the history keeps
   none. That limits a carried pixel to full coverage.
3. **The bounds are authored, and their neutral values shade every pixel.**
   `detail`: the largest relative contrast of a pixel's 3×3 a carried pixel
   may show, which bounds what a resample without a fresh sample can lose;
   the resolve writes it into the mark from the box it already builds. A lobe
   bound: the eye's travel over the interval, as an angle at the surface,
   against the narrowest lobe the material's program can write
   (`sdfMaterialGloss`). At zero each, a moved view holds nothing, as now.
4. **A fresh sample that disagrees with the carried history past
   `lightChange` drops the mark,** so a shadow crossing a carried floor is
   shaded every frame from the frame after its turn finds it.

The settle mark has four states in two bits and all four are used; the fifth
(settled and inside `detail`) can take the place of the glass mark if the
survey reads glass from the preceding frame's resolved tiles instead. No new
history word or image is needed. Build it once the still-view checks above
have passed on a presented burst, since it stands on the same hold rule.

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
     on a warm mesh store. A run of barriers is its recording thread's own
     (`VulkanGpuRecorder.BeginBarriers`), so the fork's threads share no gate
     there. For the trace to weigh: the lookups every bind and dispatch still
     make in tables the device shares (`VulkanLogicalDevice.SetGroups`, the
     recorder's bound-pipeline labels, the loss checkpoints), and the fork's
     own cost, two wakes of the pool a wave (`JobPool.Wake`). *Check:* the trace
     names the cause, and Record is read again on both backends in motion
     after its fix.
2. **The main view in motion.** The shadow classification and the world-space
   probe cache (step 5). *Check:* `world.gpu-timing` turning at the stage
   (`player.signal gamepad.rightStick 0.03 0` holds a slow turn) and over the
   route.
3. **Cadence by motion for secondary views.** A view's rate comes from what
   moves in it, its camera's measured motion across its image and the fastest
   content its world reports, under the perceptible step
   (`SdfUpdateRateTiers.PerceptibleStepPixels`). The existing cadence gate
   now follows the screen lights that reach each shading scope and the
   selected occluder records. A moving occluder can keep the same mask.
   `WorldViewGraphHost.ViewRefresh` still has only the authored display
   share when it asks for a tier. `RenderGraphRuntime.PrepareReaders`
   places the footprints before `SdfWorldPasses.ReadsPrepared` finishes
   the current table pack. The preceding `SdfMotionScope` revisions say
   what changed, with no bound on the next displacement. Holding from those
   revisions alone can miss an arrival or a camera cut. A slower tier needs
   a bound on current motion from capture and a wake on any uncovered change.
   Keep the authored rate while that bound is unknown.
   *Check:* `world.rates` reads the
   garden window at the slowest tier with the viewer standing and at the
   parallax's tier walking past it; a presented burst shows no step over the
   perceptible bound.
4. **Pooled working storage for secondary views, and windows by octave.** A
   secondary view owns its published image and its history; its working
   storage (visibility and probe records, filter and glass scratch) is leased
   by extent octave from one pool a device for the frames it renders, through
   `GpuImageLeases`, and a native session window records at its render grid
   into a corner of an octave-sized allocation, with screen emission, picking
   and capture readers mapping that sub-rect. A window's growth then stops
   installing a graph beside the old one on the frame thread
   (`ShaderPipelineRenderNode.InstallPending`). *Check:* `host.memory families
   0` reads the `session` family near its published images, its `allocated`
   within twice `peak` over the route, and no `InstallPending` sample on the
   route's frame thread.
5. **The motion kernel (programmed slots):** [visibility](visibility.md#open-build-order)'s
   V2c holds its design and check.
6. **The view atlas.** The views of one residency due in a frame are packed
   into rects of one atlas at their earned extents, and each pass kind
   dispatches once over it, a tile naming its view, so recording costs a
   residency within a wave. A mirror feeding the main view cannot share
   its dispatch with that reader. `RenderGraphRuntime.PlanWaves` separates
   history publications and `PlanJoints` excludes read edges even inside
   one wave. A dispatch has no barrier between all its groups.
   The level-three mirror and its reader alone give no
   independent pair. Count independent siblings at the stations and portals
   before attributing their record cost to dispatch count.

   For siblings, `EmitJointAt` interleaves commands but each member still
   has its own pass set, target, indirect arguments and history.
   `SdfFrameBlock.Write` sets one viewport at base zero. Raising the
   dispatch depth alone aliases the targets. Index the block, argument
   ranges and target rectangles by tile, keep each reader's history and
   external leases separate and publish the outputs back through the graph.
   *Check:* compare pictures on both backends, including a cut of one
   member, and compare `render.record.dispatches` and `render.record.jobs`
   per recorded frame when a second independent painting comes into sight.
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
8. **A recording that costs what changed in its commands.** Start here
   for the level-three portals. In the warm chapter the frame thread spent
   more time in `RenderWaves` than in capture. The recording jobs and their
   joins are work a pipeline would still pay. The profile covers the whole
   wave, so the saving from keeping commands remains to be measured.

   **First slice.** Read the warm chapter's recorded passes, jobs and
   dispatches before starting. After the slot fence retires, have the
   views pass's decision produce the dispatch and binds once. Keep the list
   across changes to buffer contents. A different pipeline, descriptor
   write, pushed word or argument range makes that slot record again.
   Acquire the current frame's leases and write its block on both paths.
   Count lists eligible for reuse and reads that forced a fresh recording
   before extending this to joints.

   Most frames a pass records the commands it recorded the last time its
   ring slot came round,
   and only the buffers they read have changed. Both backends can run a closed
   list again: Vulkan begins every list with no one-time flag and resets it
   only at its next begin (`VulkanNativeCommandBufferRecordingApi.BeginCommandBuffer`),
   Direct3D 12 resets a list and its allocator only at its begin
   (`DirectXGpuRecorder.BeginCommandBuffer`), and a slot's lists are free once
   its fence was waited (`ShaderPipelineRenderNode.WaitSlot`). Keeping the lists
   is not built, because what a recording costs is its walk, not its commands:
   deciding each pass (`ShaderPipelineRenderNode.DecidePackage`,
   `IRenderGraphPackageEmitter.Decide`) writes the pass block, takes the leases
   and commits the plans in the same call that chooses the commands, so a frame
   that kept its lists would still run all of it. Four things are owed, in this
   order, before a kept list pays:
   - *A recorder states its commands apart from its contents.* The package
     contract gains the identity of everything a pass's commands are made from
     (its pipelines, its sets and what they hold, its dispatch sizes or argument
     buffer, its pushed constants) beside `Signature`, which is the identity of
     its output, and a call that writes only what the commands read (the pass
     block, the tables) for a frame whose identity stands. `SdfWorldPassRecorder`
     is the recorder that decides whether it pays; a conversion
     (`SourceConversionPackage`) records one dispatch whose identity is its slot.
   - *The identity is the commands.* The node records through a tape under its
     counting recorder (`GpuWorkCounting`), so the ledger counts a frame that
     runs a kept list exactly as one that records, and keeps a list while the
     tape it was recorded from equals the frame's. A set's contents are part of
     the tape: a bind carries the generation of its set's last real write, which
     one door on `IGpuBindings` moves. Vulkan requires it, since a set written
     after a list bound it makes that list invalid; Direct3D 12's version 1.0
     root signatures (`DirectXRootSignatures`) leave their descriptors volatile
     and do not.
   - *Keep unchanged bindings.* `SdfScreenBindings` checks the acquired
     image and publication per slot and fills withdrawn entries. A conversion
     still writes its three descriptors every frame. Carry the same proof to
     the conversion and use update-after-bind for arrays that still change on
     Vulkan where the device offers it.
   - *A list holds what stands together.* A frame's lists are cut by last
     frame's emission times (`ShaderPipelineRenderNode.CutRun`) and a joint
     interleaves several instances' passes in one list
     (`ShaderPipelineRenderNode.EmitStages`), so a list's commands change with
     the timings and with which instances render. The cut is made by pass and
     kept while its imbalance stays under a bound, and a joint's stage is a
     list. The mesh pass's set follows the frame slot and the tables' ring
     together (`SdfWorldPassRecorder.MeshSetOf`), three slots against two, so a
     slot keeps a list for each.

   *Check:* over the gallery's route `render.record.record-microseconds` over
   `render.record.frames` falls by the share its trace gives the walk; the kept
   and re-recorded lists are counted beside `render.record.lists`; `world.counters
   gpu` reads the same work for a frame that ran a kept list and one that
   recorded; and a presented burst while walking shows motion in every frame.
9. **The walking frame's remainder on the frame thread.** Read the same
   warm loop of `gallery-quick` by chapter, with the same arming tick.
   The sampled paths and the checks for a repeat reading are these.

   - In Capture the transform pack led all four chapters. Check
     `sdf.creations.riding.visited` against moving carriers and
     `sdf.creations.packs.overlapped` against independent pose forks.
     In glass and stations compare the clearance marches and skips during
     open travel, then compare the eye and near plane near walls.
     An emitter that advances cues or poses between deliveries still
     needs its pack. `WorldCreationInstances.Rests` alone cannot certify
     its external body, state and seat inputs.
   - In Record the portals and stations spent most in the graph waves,
     including the joins around decisions and emission. Compare recorded
     commands with the jobs, workers and passes standing. A change to
     descriptor writes alone need not reduce the command count.
   - In Pack separate waiting for the leading pack from light-grid work
     and from recording uploads. `StageMinimum` uses the scheduled upload
     fork where several residencies qualify. In Pump separate upkeep on the
     preceding upload from service after the next handoff. Removing either
     can starve a standing view or serve the wrong table generation.
     A bake exchange can still wait in `SdfMeshPathBake.EnterGateOrDefer`
     after three deferrals. Measure that wait before moving the exchange
     to a publication drained by the frame.
   - Read `frameThread.allocatingIterations` and `puck host allocations`.
     A changed `SdfDisplayDemand` still publishes a detached array.
     `SdfMeshIrradiance.DrainStands` compares an outstanding reader to
     that publication by identity. Reusing the buffer before every reader
     retires would let stale work pass. Graph installation also creates
     new binding and output arrays while native windows change extent
     (item 4). Separate those stacks from report construction.
   - The queue's gaps bound idle time from above. A host stamp taken
     before `GpuSubmissionBatch` flushes and a GPU stamp from another
     clock cannot prove the queue empty. Include the compositor and map
     native submissions and completions to one clock on each backend
     before reporting exact idle time.

   *Check:* a few milliseconds of frame-thread work and zero allocated
   bytes per settled iteration in each chapter, including motion. Compare
   the uncapped rate and the queue breakdown in the same window.

For all of them, a view's image comes from one camera and one frame of its
residency whatever storage it shares; the lease a view holds from its
recording to its submission's retirement is the door.

## Options weighed

- **One world-space probe cache per residency** (step 5) beats per-view screen-space probe histories (~15 MiB per lookup, two lookups per view, plus nested views) because every view of one world queries the same probe volume.
- **Octave sub-rect allocation for windows** beats coarser octave steps (`RenderGraphExtent.StepsPerOctave`), which over-render pixels by up to 2× just past a step.

---

[Plans](README.md) · [Rendering](rendering.md) · [Open items](open-items.md#the-gallerys-per-pixel-cost-and-its-leads)
