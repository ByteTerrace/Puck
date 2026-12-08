# The GPU frame's budget

Target on the RTX 4070 at 2560×1440: keep the per-pixel pipeline well inside the 16.7 ms frame bar and under 1,000 MiB of per-pixel screen storage.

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
1. **Windows allocate by octave:** record native session windows at their render grid into a corner of an octave-sized allocation (`SdfViewSnapshot.ImageWindow`) so resizing a window does not allocate a second graph beside the first; update screen emission, picking and capture readers to map that sub-rect. *Check:* `session` family `allocated` stays within twice `peak` over the route.
2. **A prefiltered environment, if its share is the environment's.** The environment node writes the reflected sky, its panels included, at a few roughness levels, and views takes one lookup. Read first what `SDF_VIEWS_OMIT_REFLECTION` removes, since the switch also compiles out the slots' reflection read (`sdfViewsReflectionShare`) and the lobe's directional albedo. At the waystation (RTX 4070, Direct3D 12, 1920×1080, views 5.14 ms) it removes 1.45 ms. Neither the panel loop of `worldEnvironmentReflection` nor the slots' share and radiance reads, each compiled out alone, removes any measurable time, so what is left is the map's read, the programmed roughness (`sdfMaterialGloss`), the lobe's albedo, or the registers the whole term holds live. The planes are a second output of the reduction pass (`sdf-sky-environment-reduce`), bound as a World table beside the map; a sky that authors panels keeps the exact panel loop for a mirror. *Check:* `SDF_VIEWS_OMIT_REFLECTION` removes under 0.4 ms.
3. **Coarse-pyramid skipping in reflections:** `views-reflections` currently takes ~28 march steps on floors because near pixels fill coarse nearest-depth cells. Track farthest depth beside nearest (or test coarse levels against the ray's receiver) so `views-reflections` stays under 0.5 ms.
4. **What is left of a draw's motion per pixel:** the surface pass writes each hit's motion into the record's motion plane from the triangle it already placed (`sdfMeshTriangleMotion`), and the upload writes every draw's still bits once (`SdfMeshStill`), so a reader of a draw's motion reads one word. Two view-dependent tests still run per pixel: a thinned draw's size at both viewers while the viewer moves (`sdfMeshThinScale`, which places the draw's root through its pose and carry twice), and a bent draw's preceding lean (`sdfMeshBendOf` at the preceding flow), which belongs in the pose kernel beside the lean it already poses, kept where a view's preceding flow is the residency's. *Check:* `resolve` under 0.7 ms standing and moving, and `surface` no higher than before the motion plane.
5. **One probe cache per residency:** replace per-view probe histories (~60 MiB per view at 1440p) with one world-space hashed cache shared across views of a residency. *Check:* no view holds a probe history; rated nested views gather only newly entered cells.
6. **Packed integer mesh target:** shrink the mesh visibility target to two integer words (`uint2`, drawing depth from the depth attachment) and update the pyramid, occlusion, probe lookup and reflection passes.
7. **Verify slot limits and built timings:** read `world.gpu-timing` in a quiet window for `surface` (<1.2 ms), `views-probes` (<0.8 ms), `views-reflections` (<0.5 ms), `resolve`, glass pool counters (`slots`, `slots-claimed`, `tiles-unslotted`), and `sdf.world$views-probes` `lights-rounded` / `groups-without-extras` (grow `SdfViewsProbeListedLights` or the extra-slot pool if either is non-zero). Verify four-seat placement (`main$place$1` single dispatch) on both backends.
8. **The whole-table light walk as its own compile.** A view of `SdfViewsTiledLights` lights or fewer walks its light table rather than building tile lists (`sdfViewsTilesLights`), which took 1.13 ms off the waystation's filter pass on the RTX 4070 and 1.15 to 1.72 ms on the RTX 2060. The choice is made at run time, so views still holds the tile lists' reading code and its registers: compiled out (`SDF_VIEWS_OMIT_LIGHT_TILES`), views runs 0.47 ms faster again (4.79 against 5.27 ms, same World and weather). Specialize the views units on the side of the threshold a view's light count stands, so a world crossing it compiles once. The rest of views at that view, by the split switches: the light walk 2.8 ms (and 1.0 ms of the filter pass), the probe lookup 1.5 ms (and 0.6 ms of `views-probes`), the reflection term 1.45 ms (step 2), the materials 0.1 ms. *Check:* the waystation's views at the compiled-out figure, and the lights lab's 512-lamp avenue keeping its tiles.
9. **A heavy sample walked by a wave, not a lane.** A bake window's time is at least its heaviest sample's walk run by one lane, and on the official world's heaviest field (8,152 masked instructions) a searched row is one lane's serial pass through those instructions at every tap: on the RTX 4070 (Direct3D 12, a cold store) its windows of 1,093 to 39,303 rows ran 100 to 141 ms each, whatever their rows, each a hitch on the queue the frame waits behind. Spread one sample's walk across a wave's lanes (the instances divided among them and their distances reduced) where its instructions pass the knee's share, so a heavy sample costs its instructions over the wave's width. *Check:* no bake job past the frame allowance by more than its floor at the official world's cold bake on Direct3D 12 and RADV.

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
4. *A glossy surface's diffuse at the quarter rate.* A tile is still only where its material's lobe is no narrower than
   roughness 0.2, so a wet scene quarter-rates nothing: at the waystation (RTX 4070, Direct3D 12, 1920×1080) the
   filter's `rate-tiles` row wrote 10 tiles of about 27,700, every pixel shading at full rate under the wetted programs.
   The light walk (2.8 ms) is not the smooth part there. The wet cobbles' `celPaint` light phase bands diffuse and
   highlight with one `celBand` over the same visibility, the rain's ripples move the shading normal, and one walk
   already shares each light's reach, probe and cascade visibility between the diffuse and the lobe, so a second
   diffuse walk at another rate would repeat most of its cost. What can be shared across a cell is the probes' diffuse
   (about 1.5 ms of views): a directional irradiance payload the probe records already hold, evaluated with each pixel's
   own shading normal, reused only between taps of one receiver, material and tangent plane, and only where the
   lighting signal itself (not the composed colour the resolve now marks) passes its own smoothness test, falling back
   to a full-rate evaluation elsewhere. Material response, compose, local adaptation and ink stay per pixel, and the
   resolve keeps receiving the full-rate composed sample. *Check:* the waystation's views falls by at least 0.8 ms, and
   a capture series of its wet cobbles from both sides, with a moving shadow and camera, shows no lost glint or crawl.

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
  every entry), the 3×3 gather, the nearest hit's previous point (the motion plane),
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
   build together (`sdfViewsTileLights`); they need a sub-tile form first
   (below).

**The survey costs what it reads.** On the RTX 4070 at 2560×1440 the survey
added about 0.3 ms to `surface` against the 0.1 ms the step allowed, and the
filter did not fall, since a quarter tile's group still runs 64 lanes. Read
from the quarter gate's kernel, the survey ran after the shadows, at the
group's tail, as a chain of memory waits the whole group sat through:

- the first barrier waited on one lane a tile walking the anchor's draw
  (`sdfMeshDrawUnmoved`: its flags, then two sets of pose words, then its
  slot's rows) and then loading its material, wait after wait, while 255 lanes
  idled;
- every lane then read the history's receiver word and, behind it, the
  identity word, two waits in a row;
- up to 64 lanes then narrowed one group word with an atomic each, and a
  second barrier waited for them before the anchor wrote the tile's word;
- the draw's resolved record stayed live across the shadow phase to feed the
  first step, and the tail rebuilt the camera ray (`sdfPixelAt`) for the ray's
  origin alone.

The surface group is register-heavy, so few groups share a multiprocessor and
those waits are not hidden by other work.

*The first change (built).* The survey starts as soon as the record's
identity, material, point and normal are known, ahead of the occlusion phase
(`sdfViewsRateSurveyBegin`), and ends after the shadows
(`sdfViewsRateSurveyEnd`): the occlusion's and the shadows' own barriers
publish the anchors, a tile's cleared bits are joined across the wave
(`WaveActiveBitOr`) into one group atomic a tile a wave, and one barrier later
the anchor writes the word. The tail holds one barrier rather than two.

**It still waits where it starts.** Read again after the split, the survey
costs 0.27 to 0.33 ms of `surface` on the RTX 4070 and 0.43 to 0.55 ms on
RADV, registers unchanged and no spill, against its 0.1 ms bar. Bandwidth does
not explain it: two words a pixel at 1920×1080 is about 16 MiB, a few hundredths
of a millisecond on either device. Latency does (an inference from the kernel,
to be read with a capture): `sdfViewsRateSurveyBegin` *uses* everything it
loads before it returns, so the waits it issues are paid where they are issued,
before the occlusion, not under it:

- the anchor's lane walks its draw (`sdfMeshDrawUnmoved`: the record's flags
  and slot, then both pose sets and the slot's two rows) and then its material
  (the material's base, then its words), four or five dependent rounds to
  memory, while every lane of its wave waits at the branch and the other waves
  wait at the occlusion's first barrier;
- every hit lane then reads its two history words and compares them at once,
  one more round.

The surface group is register-heavy, so few groups share a multiprocessor and
nothing else runs under those rounds: the frame pays about five rounds for
each turn of groups a multiprocessor runs. At 8,160 groups over NAVI33's 32
multiprocessors, one or two groups resident on each, that is of the order of
the half millisecond read (an estimate, not a measurement).

**The second change: nothing is waited on at the start.**

1. *One moved bit a draw.* The anchor stops walking its draw. The tables
   publish one bit a draw a frame, set where the draw moved since the frame
   the previous tables hold (below), and the anchor's draw is unmoved where its
   bit is clear and its slot is not one the view's pose overlay replaces
   (`sdfViewPoseSlot`; the slot is already in the record value the stage
   holds). The bit's load is indexed by the draw the visibility sample names,
   so it is issued beside the hit's own resolve and is in hand when the survey
   starts.
2. *Every lane knows whether its tile can be still.* A lane's own draw, its
   own material's screen test and its own moved bit decide whether it reads
   the history at all: where the tile turns out one surface, every lane shows
   the anchor's draw and material, so a lane whose own draw moved or shows a
   screen is in a tile whose anchor is not still, and the bits it would have
   cleared are not set. Moving bodies and screens stop reading history.
3. *The glossy test moves to the filter.* The narrow-lobe test reads the
   material, which the survey needs for nothing else; the filter's first lane,
   which already reads the anchor's record and its material word to compare
   neighbours (`sdfViewsRateDecide`), loads the material beside the
   neighbours' words and rules the tile out there. `SdfViewsRateStill` then
   means: the anchor's draw unmoved, no screen, every pixel reprojecting
   smooth. The filter's qualification is unchanged.
4. *The history words are compared at the tail.* `sdfViewsRateSurveyBegin`
   issues the two history loads and returns the words; `sdfViewsRateSurveyEnd`
   compares them, so their round runs under the occlusion and the shadows.
   The price is the two words (and nothing else: the point, keys and normal are
   live to the tail already) held across those phases; RADV's register count
   decides whether it is paid (*check* below). If it raises the surface
   kernel's registers past an occupancy step, the comparison stays at the start
   and only the first three changes are kept.

Nothing else of the survey is paid for nothing: the group words are 40 bytes a
tile, the wave join is two tiles a wave64, and the detail row costs a branch
when counting is off. The surveyed word changes only by the glossy test's
move, which the filter makes instead.

**One change record, and the moved bit as its first reader.** "What changed"
is answered today by the scene emitters' journals, `SdfMovedTransforms` (the
transform slots each frame rewrote), `SdfWorldTables.NoteMotion` (each staged
change with its box before and after), `StaticDrawRevision`, `ChangedBoxes`
and `TryDifference` ([the system map](system-map.md#what-changed)). The system
map is right that no one *set* serves them: the light must not see a retier
and the shadows must. But they can read one *record* in which every change
says what kind it is, each reader keeping its own filter and its own cursor.
The record is the tables' staging, which already sees every change a pass
can show, row by row (`NoteStagedRow`, `NoteSkinnedRows`, `DecideMotionSlot`,
each ending in `NoteMotion`):

- *An entry* is a draw row, or a slot, with its box before and after, and its
  kind: pose (the record's pose words, or the slot's row a draw rides),
  shape (another mesh or clip in about the same box, a tier swap,
  `SdfMeshDraw.Reshapes`), presence (live or absent), caster (casts or not)
  and reseat (a history cut, which reads still). A construction edit adds an
  entry of the same form at its own granularity: the edit's box and its dirty
  pages, with the certificate change as its kind.
- *It is kept* as `SdfMovedTransforms` keeps slots: a journal of the last
  `SdfMovedTransforms.History` stagings (`GpuChangedRows` with its reader and
  cursors), so a reader that skipped frames reads every entry since its own
  endpoint, and one owed everything (a new reader, a history overrun) takes
  its own whole-table path.
- *The moved bit* is the record's pose and shape entries of this upload
  mapped onto a bit a draw: a draw row's own entry, each row riding a slot
  with a pose entry (`m_rowsByFrameSlot`), and the rows that move every frame
  by construction (a skinned or displaced draw, which `sdfMeshDrawUnmoved`
  answers moved). A reseated or seeded row reads unmoved, since its previous
  pose is seeded from its current one. It is written once an upload, after the
  pose upload and from the same runs that decide which rows the previous
  tables copy (`m_changedMeshMatrices`, `m_changedTransforms`, the seeds), and
  it stands while a held frame keeps its motion (`KeepsMotion`).

How each of today's answers would read the record (not built here):

- *The distant shadow map* (`StaticDrawRevision`) moves when an entry of a
  static caster's kind caster, presence or shape-without-retier arrives
  (`SdfMeshDraw.SameCaster`); `NoteMotion`'s hand-off to `SdfWorldShadows.Moved`
  becomes the shadows' cursor over the same entries, so the shadows stop being
  a side effect of staging.
- *The light* (`ChangedBoxes`) reads pose, presence and shape entries of
  static draws whose shape kind is not a retier, mapped from rows onto its
  trace draws, and unions their boxes into its change hierarchy; its compare
  of two trace snapshots stays only as the path a cursor that fell out of the
  journal takes.
- *Navigation* (`IRegionalContactField.TryDifference`) runs on the authority,
  against contact fields, not the render tables, so it reads the edit-level
  entry, the edit's box, from the same record's construction side, and keeps
  its field difference only for a change no edit names (a whole install).

**Invariants.** A clear moved bit means `sdfMeshDrawUnmoved` would answer
unmoved for the draw's view-independent tests: the bit is derived from the
rows the upload wrote whose pose words or ridden slot changed, which are
exactly the rows where the current tables differ from the previous ones, and
the tables' upload is the one door every pose write and every previous-table
copy passes (architecture item 2 below). A row the upload could not judge (a
table seeded whole, a grown table) is marked by its seed, and a seeded row
reads still in both tests. The bit is conservative where the copy is
coarser than the test (a slot's third row, which the test does not compare,
marks it moved), which costs a tile its rate, never its image. The view's pose
overlay stays in the reader, since it differs per view.

*Checks.*

- The surface detail row `rate-survey` (`world.counters gpu pass
  sdf.world$surface`) reads the tiles surveyed as steps and the hit pixels that
  read the history as texels; at the gallery spawn with `high` the steps read
  every tile of the render extent, at least the filter's `rate-tiles` steps,
  and both rows read zero after `world.views-rate 1`. After the second change
  the texels fall by the hit pixels of moving draws and screens.
- RADV kernel statistics for `sdf-world-surface` (`puck kernel-statistics
  --kernel sdf-world-surface`): registers no higher than at the quarter gate,
  no spill; for the second change's fourth step, no higher than without it.
  The survey's tail runs one barrier where the occlusion or shadows fenced
  (every shipped quality) and two only where neither phase ran one.
- `world.gpu-timing` `surface` with the rate on against `world.views-rate 1`,
  same World and window: under 0.1 ms apart.
- The views bins' quarter rows at the gallery spawn read the same count before
  and after the second change, since the glossy test moved rather than
  changed; the moved bit's agreement with `sdfMeshDrawUnmoved` is read once
  under the debug layer by a resolve built to compare the two and count
  disagreements, which must read zero on the gallery route.

**The light lists' sub-tile form** (step 3's prerequisite; designed, not
built). `sdfViewsTileLights` builds one tile's lists with a 64-lane group:
group words for the depth span, the two boxes, the least received light, the
probe-occlusion intersection and the two lists' counts, the two 256-entry
cluster lists (`SDF_CLUSTER_LIGHTS_BUFFER`), the rank sort
(`sdfClusterLightsSort`) and the occluder narrowing
(`sdfClusterNarrowOccluders`), every loop striding 64 lanes. The sub-tile form
keeps that one implementation and makes its span a compile-time pair:
`SDF_LIGHT_TILE_LANES` lanes a tile (64, or 16 for a quarter tile's sixteen
sampled pixels) and `SDF_LIGHT_TILES_PER_GROUP` tiles a group (1 or 4). Every
group word becomes an array a tile slot (`lane / SDF_LIGHT_TILE_LANES`), every
strided loop strides `SDF_LIGHT_TILE_LANES` from the lane's index within its
tile, and the barriers stay group-wide, so four tiles run the builder in
lockstep and every lane reaches every barrier. The fixed 64-lane spans that
remain move onto the stride: the probe ring's 36 cells (three turns of 16
lanes), the tile shares' 64 words (four a lane). Two pieces do not carry over
by changing a stride:

- *The list append.* `PUCK_DEFINE_GROUP_APPEND` takes one atomic a wave on the
  counter its first lane names, which is right only while every lane of a wave
  appends to the same list. At 16 lanes a tile, a wave of 32 or 64 lanes holds
  two or four tiles, so its lanes name different counters. The append visits
  the distinct counters its kept lanes name with a loop every lane stays in,
  exiting on a wave-uniform value (the form `puckCountDetail` uses), one atomic
  each and the rank among the lanes of that counter. Where every lane names
  one counter (64 lanes a tile, or a wave no wider than a tile) it takes one
  turn.
- *The sort.* The rank sort holds each lane's entries and ranks in registers,
  four and four at 64 lanes. At 16 lanes that is sixteen and sixteen, 32
  registers held through the sort in a kernel whose registers bound its
  occupancy. The 16-lane form sorts in group memory instead: a bitonic network
  over the list padded to a power of two, each stage a compare-exchange a pair
  and a group barrier, run to the stage count of the group's longest list
  (read once from the four tiles' counts), so the four tiles stay in lockstep
  and nothing is held across a stage. The skip for a list already in order
  stays.

The glass stage, which shares the sort and the narrowing, keeps one tile a
group. Group memory: four tiles' lists are 8 KiB beside the window, read from
the kernel's `shared` statistic before the filter's quarter kernel is
specialized. *Checks:* the full-rate filter's
light-list words (`sdfShadeTileLightsWord`, the shares) are equal bit for bit
before and after at the spawn (the 64-lane case compiles to the same
builder); a quarter tile's lists from the 16-lane form equal those the 64-lane
form builds from the same sixteen points; and `views-filter` falls by about
three quarters of the quarter tiles' share of the taps and the lists.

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
2. **The main view in motion.** The draw's moved bit (step 4) behind one door
   that every pose write passes, the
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

The temporal history is split into double-buffered motion-following metadata (`HistorySurfaceWords`, 3 words/px) and one retained eight-phase colour window (`HistoryWindowWords`, updated in place for stationary pixels and restarted on motion), with air written once per render sample (`SdfWorldPackage.SampleAir`). The surface pass writes each hit's motion into the visibility record's motion plane, so `resolve` reprojects without walking a mesh's triangle.

## Options weighed

- **One world-space probe cache per residency** (step 5) beats per-view screen-space probe histories (~15 MiB per lookup, two lookups per view, plus nested views) because every view of one world queries the same probe volume.
- **Octave sub-rect allocation for windows** beats coarser octave steps (`RenderGraphExtent.StepsPerOctave`), which over-render pixels by up to 2× just past a step.
- **Fused views-and-filter kernel** was measured slower due to lost occupancy across program-specialized jobs and is not pursued.

---

[Plans](README.md) · [Rendering](rendering.md) · [Open items](open-items.md#the-gallerys-per-pixel-cost-and-its-leads)
