# The GPU frame's budget

The owner's ruling is that an RTX 4070 has no reason to strain on the debug
world, a few rooms, a valley and exhibits, and that the per-pixel pipeline is
redesigned to a budget, not shaved pass by pass, so there is headroom for a
bustling city of hundreds of lights and thousands of movers
([AGENTS.md](../../AGENTS.md#change-is-the-default)). This memo sets that budget,
says where the frame stands against it, names the design that meets it and
orders the work. It owns the [rendering plan](rendering.md)'s main-view item;
the [illumination plan](illumination.md) keeps the lighting decisions it cites.

Every reading here is attribution from one lane's windowed Worlds beside other
lanes' work on the same machine: it says where time goes, never whether a bar
is met. Bar readings are the lead's
([how the bars are read](streaming-and-memory.md#how-the-bars-are-read)).

## The budget

The target is a GPU frame of 8 ms at 2560 by 1440 on the RTX 4070, Direct3D 12,
with every pixel shaded (`renderScale: 1`), and under 1 GiB of per-pixel
storage for the main view. Half of the 60 Hz period is then free for content
the debug world does not hold.

| Stage | Passes | Now, ms | Budget, ms |
|---|---|---|---|
| Geometry | `mesh`, `pyramid` and the occlusion kernel between the mesh phases | 0.8 to 2.4 | 1.2 |
| Surface | `surface`: normals, ambient occlusion, cascade shadows | 1.9 | 1.0 |
| Indirect light | `views-probes` | 2.0 to 3.6 | 0.4 |
| Light selection | `views-filter`, `views-bins` | 0.95 | 0.4 |
| Shading | `views` | 1.9 standing, 2.5 moving | 1.6 |
| Ink | the edge search in `views-filter`, the ink phase in `views` | about 0.9 (scaled, below) | 0.4 |
| Glass | `glass-clear`, `glass`, `glass-tiles`, `glass-shade` | 0 to 0.9 | 0.4 |
| Reconstruction | `resolve` | 1.9 moving, 2.5 standing | 0.7 |
| Sky and display | `sky`, `composite`, the bloom pyramid, `display` | 1.5 | 0.9 |
| Other views and the root | nested views, `main`, the environment | 1.5 to 4.1 | 0.7 |
| The world's shadows | the residency's upload | 0.5 | 0.3 |
| **Frame** | | **13 to 16** | **8.0** |

The main view's rows are `world.gpu-timing` at the stage with the camera
standing and the route's chapter means moving; the others are the route's.
The `views-probes`, `surface` and `resolve` rows are readings of the kernels
before steps 1 and 2 and the reconstruction changed them, and none has been read since.

Ink's share is taken from shading, where the outline it replaced read its
neighbours. Its row is the difference `SDF_VIEWS_OMIT_INK` makes
(`passes/sdf-views-split.hlsli`) outside the gallery, the Moth and the
gallery's walls inked, in a window of 1280 by 900: `views-filter` 0.56 ms
against 0.36 ms and `views` 0.95 ms against 0.87 ms, so about 0.2 ms of search
and 0.07 ms of phase over 1.15 million pixels, which is about 0.65 ms and
0.25 ms at 2560 by 1440 if both follow the pixel count. It is over its share,
and the search is where: it loads four tile entries a pixel where the filter
alone loads two, each with a read of its draw's record for the object key,
seeds two pairs an entry through group atomics, and scans up to sixteen mask
lines a pixel in a seeded tile. Decoding each entry's normal once did not move
the reading, so the arithmetic is not the cost; the next cut is the memory
traffic (the key in the visibility record with the bake's part word, or seeds
written by the surface pass, which already holds each hit).

Per-pixel storage of the main view at 2560 by 1440 (`host.memory families 0`):

| Storage | Now, MiB | Budget, MiB | How |
|---|---|---|---|
| Stationary window (`historyWindow`) | 141 by arithmetic | 250 | A colour word a phase and one sample's air in two words (`SdfWorldPackage.HistoryWindowWords`), [below](#reconstruction) |
| Probe records (`viewsProbes`) | 64 by arithmetic | 80 | A cell of four pixels a side with interpolation, as built |
| Probe history (`viewsProbeHistory`) | 30, two copies, by arithmetic | 60 | One world-space cache a residency in place of a history a view; the glass lookup's history is the glass pool's |
| Glass pool (sums, image, the glass lookup's records and history), tiles and arguments | 8 at the pool's floor, 81 with glass over a tenth of the tiles and 392 over every tile, by arithmetic | 40 | A slot for each tile the view's glass can cover ([step 8](#the-steps)), shrunk once the glass leaves |
| History surface and colour | 141 by arithmetic | 120 | Three words a pixel (`SdfWorldPackage.HistorySurfaceWords`) in two copies; the transport is no longer accumulated |
| Visibility records, mesh target and depth | 211 by arithmetic, the barycentric plane's 14 included | 150 | The target's draw and triangle as two integer words and its distance from the depth ([step 8](#the-steps)) |
| Lit images, sky runs, transport, reactivity, filter | 267 by arithmetic, the samples' air included | 200 | Sky runs at half size; a temporal view keeps no lit image of the output extent, since the composite reads the history colour |
| The root's frame (`main`) | 230 | 60 | The stages are gone with the one placement pass; what is left is one published image a frame in flight |
| **Total** | **about 1,025 for the main view by arithmetic, the glass pool at its floor** | **under 1,000** | |

The arithmetic is each storage's declared bytes a pixel at 2,560 by 1,440
(3,686,400 pixels, 57,600 tiles of 8 by 8) times its instances: one for a
retained storage, two for history, three for the view's published `color`. The
glass pool holds, for each tile the view's glass can cover, a sums slot
(`SdfWorldPackage.GlassSlotWords`, 4,616 bytes), an image slot
(`GlassImageSlotWords`, 768), the lookup's records for the tile's four cells
(`ViewsProbeWords` each, 1,168) and their history in two copies
(`ViewsProbeHistoryWords` each, 544): 7,096 bytes a slot. The glass tiles hold
seven words a tile (1.5 MiB) and the arguments three (0.7 MiB). At the pool's
floor of one step, a sixty-fourth of the tiles (900 slots), that is 8 MiB, about 2
bytes a pixel; a bound of a tenth of the tiles, fitted at twice itself in whole
steps, holds 11,700 slots, 81 MiB; and glass over every tile 392 MiB. Before the
pool, the glass held 460 MiB whatever was in view. With the pool at its floor the
view's own storages sum to about 292 bytes a pixel, 1,025 MiB; the window, the
history surface and the lit image of the output extent held 96 more, 337 MiB,
before [the reconstruction below](#reconstruction). Reaching 1,000 MiB, about 284
bytes a pixel, takes the remaining rows' steps: the target as integer words (8)
and the sky runs at half size (24).

## Where the time goes

Read on the stage with the camera standing, by live levers and by the views
kernels' compile-out switches (`passes/sdf-views-split.hlsli`), one at a time
against the same frame:

- **`surface`**: about half is the cascade shadows (`world.shadows off`), a
  quarter the ambient occlusion (`world.ao off`), and a fifth the record's
  load, normal and store.
- **`views-probes`**, as read before the coarser lookup of step 1, when a
  cell was two pixels a side: a third remains with `world.indirect off`, which
  is the classification of each cell's four pixels and the state it writes.
  The rest resolves each gather into a slot: sixteen corners of 25 words each,
  for the representative and for each pixel that gathers for itself. Moving
  through foliage, where many pixels gather for themselves, it is the largest
  pass after views.
- **`views-filter`**: two fifths is the tiles' light masks
  (`SDF_VIEWS_OMIT_LIGHTS`), the rest the occlusion and shadow filter, and in
  a view that inks the edge search beside them (`SDF_VIEWS_OMIT_INK`). In the
  hall: 1.65 ms, of which the masks about 0.6 ms and the edge search about
  0.5 ms (1.05 ms without the masks, 0.55 ms without both).
- **`views`**: a fifth with the shading compiled out
  (`SDF_VIEWS_OMIT_SHADING`: the load, the hit door, the store). Of the rest,
  the light walk (`SDF_VIEWS_OMIT_LIGHTS`) and the reflected environment
  (`SDF_VIEWS_OMIT_REFLECTION`) are the two large parts and the material layers
  (`SDF_VIEWS_OMIT_MATERIALS`) the small one. In the hall at 2560 by 1440 the
  light walk is most of the pass: 5.6 ms with it, 2.1 ms without, 0.5 ms with
  the shading out, over about eleven light visits a pixel (40.8 million a frame,
  counted with a scratch tree adding to `sdfWorkGradients` in the walk). The
  traced lights' probe reads (`sdfViewsLightVisibility`) are a tenth of a
  millisecond of it, so the cost is the visit's own shading (the light phase
  and `sdfLightResponse`) at the kernel's occupancy, and a cut there is fewer
  visits a pixel or a cheaper visit, never a cheaper visibility read. The
  view's light cutoff (`sdfLightCutoffFade`) took the visits from 7.3 to 3.9 a
  pixel (`gpu.lights.visited`). The walk sets the specialized binned kernel's
  registers: Vulkan's pipeline statistics read 168 with it and 128 with
  `SDF_VIEWS_OMIT_LIGHTS`, twelve warps a multiprocessor against sixteen. A
  reload whose walk iterated without shading read 2.7 ms against 4.4 ms, one
  that ran the default response alone 3.75 ms, so of a visit's shading about
  three fifths was the default response and two the authored light phase.
  The occupancy does not set the walk's cost. Read in the hall on Vulkan with
  `--debug-layers basic` on a shared machine (attribution), by reloads that
  compiled parts out: the walk alone, at 96 registers, cost 1.2 ms against 0.5 ms
  without it; the walk in a pass of its own at 128 registers (`views-lights`,
  built and taken back out) cost about 2 ms, as inside views, and the two passes
  together read 4.2 ms against the unsplit pass's 3.55 ms. What does set it: each
  traced visit's share of the pixel's probe slots, 0.7 to 0.8 ms of it
  (answered 1, the walk-only kernel read 0.97 ms), whose reads waited on one
  another behind branches on each slot's share (reading them together took
  `views` from 4.0 ms to 3.55 ms) and lay in a slot's scattered planes (the
  filter now resolves them once a tile, `sdfViewsStoreTileShares`). Beside the
  walk, of what is left: the reflected environment about 0.5 ms
  (`SDF_VIEWS_OMIT_REFLECTION` on a kernel with no walk, no material layers and no
  surface phase took it from 1.27 to 0.76 ms), the ink phase 0.15 ms, and every
  program's arm shading where the wave's lanes part between programs about
  0.3 ms (one arm a wave read 3.69 ms against 4.0 ms).
- **`mesh`** in the forest: the selection marks count 15.7 million triangles
  drawn in the main view, four a pixel, about two in five of them at the
  collapse's coarsest levels. The pass is bound by its triangles more than its
  vertex work: a PIX capture counts 14.9 million primitives into the clipper and
  10.2 million of them culled (facing away or covering no sample), and indexed
  draws, which halved the vertex invocations (33.5 to 15.9 million), took an
  eighth off the pass. Copies of a creation share one mesh at the tier its nearest copy
  demands, and each copy draws the level its own pixels allow. The chain's steps
  of eight cells (a quarter cell, then two) held every tree between about 9 and
  75 m at the quarter-cell level, 50,000 to 130,000 triangles a tree, so the
  chain now takes a level each doubling of the error, and a draw's error projects
  at the sharpest its own box can show rather than the frustum corner's
  (`sdfSelectionViewPixels`). Counted offline over the forest's 4,583 copies
  from the stop's camera, with each species' CPU bake and no occlusion, the
  copies in view select 26 million triangles where they selected 41 million.
  Two walls followed, both now answered in the [virtual geometry
  plan](virtual-geometry.md): thin foliage whose collapse stalled (D1: the
  collapse keeps thin parts, a fern's 26 mm level 1,648 triangles where it kept
  17,342) and trees whose box reaches within a few metres of the eye drawing their
  merged mesh whole (D4: clusters inside a draw, each levelled and culled by its own
  box). Counted the same way over the eleven species the forest draws most, the
  stop's view selects 15.3 million triangles where it selected 23.9 million. What
  remains is ferns between 5 and 40 m, whose finer levels stay dense where their
  fronds crowd at the base (69,000 triangles at 6.5 mm), leaf litter at its 12 and
  24 mm levels, and the trees' clustered levels.
- **`resolve`**: about 3 ms in every gallery shot and 2.66 ms in the near-empty
  Moth lab at 2,560 by 1,421 with the clock at 2.8 GHz, so its cost was fixed
  per-pixel structure, not content: a 13 by 13 tile of nine words a sample with
  a feature test a sample, and a window of 25 words a pixel. The pass as rebuilt
  ([reconstruction](#reconstruction)) loads a 12 by 12 tile of each sample's
  colour, record and reactivity, with no air and no feature test, and a
  complete pixel reads one window word, its history
  colour and its history surface's three words; it has not been read since.
  `world.temporal off` removes the pass and a third of the probe lookup with it.
- **`main`**: the root places every view and pane in one pass
  (`RenderGraphPackageCatalog.PlaceViews`, `WorldRootGraph`), which writes each
  output pixel once and draws nothing while one view stands for the world, so
  `world.counters gpu node main` reads no dispatch in single-seat play. Before
  it, each of the layout's eight views had a pass of its own that copied the
  whole image whether or not the view was shown: 0.8 ms.
- **Render scale**: at `world.render-scale 0.75` the main view costs about
  seven tenths of its full-rate time. Every pass before the resolve follows the
  samples; the resolve does not.

Two conclusions follow. The frame is already a visibility buffer with deferred
shading: the mesh target holds a draw and a triangle, the surface pass writes a
record a pixel, and views shades records (`SdfWorldPackage.NativeFragment`). No
candidate replaces that shape. What costs is that a shading kernel which does a
lighting input's work itself runs it for every wave that holds one pixel
needing it, at the occupancy its largest input leaves it
([gpu cost](../../.claude/skills/rendering/references/gpu-cost.md#registers-set-occupancy-occupancy-is-not-speed)),
and that each input keeps storage sized for its worst pixel.

## Where the memory goes

The route's worst reading was not a pass's cost. In the garden painting chapter
a nested view's `surface` pass read 21 ms, where the same kernel shades the
whole display in under 2 ms. The device had run out of local memory. The
process's ledger (`host.memory`'s `pool device`) peaked past what the operating
system budgets the process (`segment local`'s `budget`), and from then a pass
that touches memory the system has moved waits for it, whichever pass that is.
Over the route on both backends and both loops, only the chapter whose peak
crossed that budget read so; on a smaller window, or with the peak under the
budget, the same walk reads like every other chapter. The paging itself was not
captured, so the mechanism is an inference from that correspondence. A pass
that reads far above its kernel's cost is read beside `host.memory` first.

The RTX 4070's profile authors a device budget of 8 GiB (`deviceMemoryMiB`).
Storage that a view or a world cannot render without is granted past the limit
(`over-limit-grants`), so the budget did not hold: the families below
(`host.memory families 0`, MiB) held 5.8 GiB at boot and 8.3 GiB by the second
loop, under 10.4 GiB of device blocks, and a resize or a second large view on
top of that crossed what the system gives the process.

| Owner | Boot | Second loop | What it is |
|---|---|---|---|
| Mesh regions | 2,430 | 2,100 | The debug world's meshes, then resident twice at about 1 GiB each; now one region a device, at 12 bytes a vertex |
| The main view | 2,020 | 2,020 | The storage table above |
| Irradiance volumes, traced scenes and programs | 620 | 1,370 | One set a residency |
| Nested views | 0 | 1,050 | A window once walked up to kept a display's worth |
| Other worlds' shadows and views | 0 | 950 | Three entries, spare pairs and glass extinction a residency |
| The world's shadows | 335 | 370 | |
| The root | 250 | 250 | |
| Room in device blocks no family names | 700 | 2,000 | Blocks the churn of resizes and shadow layers leaves part filled |

Four causes. This memo owns the per-pixel storage a view holds (the table
above and the first cause); [the memory plan](streaming-and-memory.md#the-build-order)
owns residency, the mesh budget and shadow allocation, which the other three
are evidence for.

1. **A view out of sight kept the storage of the extent it was last seen at.**
   A window fills the display as a body walks through it, and nothing shrank it
   afterwards, since a view no schedule reaches renders nothing. Such a view
   now renders at its least share until its node installs that extent
   (`WorldViewGraphHost.ReserveShrinks`).
2. **A world no window shows was resident at full detail.** A session view no
   fit measures demanded meshes at its whole image from wherever its camera
   stands, so the debug world's second residency, seen through a window inside
   a painting, held the same gibibyte as the one the seat stands in, and the
   one detail bias coarsened both to fit. Holding such a view's demand to the
   display pixels it is presented over did not shrink that region
   (`world.residency`'s `region-named` read the same, above its
   `region-budget`, with the bias at its ceiling), so the lever is one
   residency a world, not demand
   ([nested views](streaming-and-memory.md#nested-views-fitted-windows-authored-quality-and-standing-feeds)).
3. **The debug world was resident twice.** A session whose stream is not what a
   whole reader is handed (`WorldSceneShare.SharesAuthority`) renders a scene of
   its own, and every such session of one world shares one
   (`WorldSharedScene`). That scene is a residency with its own shadows and
   irradiance volume, and it held its own mesh region. Every residency on a
   device now names its meshes in the presentation's one region
   (`SdfMeshRegionStore`, through `SdfResidencySelector.AttachStore`), so a mesh
   the library shares on the host (`SdfMeshLibrary`) is placed once on the
   device whichever residencies draw it.
4. **Resizes and shadow layers churn the blocks.** A window's extent moves in
   sixteen steps an octave (`RenderGraphExtent.StepsPerOctave`), each a whole
   new graph beside the old one until it retires, and a pressure trim gives
   back shadow layers the next frame takes again (`world.residency`'s `shadows`
   line counts the `trims`, and `host.memory`'s `over-limit-by` names the
   layers granted past the limit). The window's part is this memo's: an
   allocation at the octave with the render grid moving inside it, as the main
   view's does, once the storage table's rows shrink what an octave holds.

## The design

**Each lighting input is resolved once, by a lean kernel of its own, into a
compact record a shading sample reads whole. The shading kernels hold no
input's machinery.** A wave pays for every lane's path, so an input whose slow
case lives in the shading kernel taxes every pixel near one that takes it; an
input resolved ahead costs its own pixels, in a kernel whose registers are its
own. The same rule sizes storage: a record holds what a sample reads, and what
only some pixels need lies in a pool, not in every pixel's record.

| Input | Resolved by | Record |
|---|---|---|
| Indirect light and traced-light visibility | `views-probes` | A slot: blended cubes, the corners' total weight, and the occluded traced lights (`sdf-views-probes.hlsli`) |
| Lights that reach a sample | `views-filter`, by cluster | A list of light indices a cluster, any count |
| Shadow visibility | `surface`, after a classification by each layer's block bounds, which the shadow upload reduces (`sdfMeshShadowClass`) | The record's shadow word |
| The reflected scene on screen | `views-reflections`, in a reflecting temporal view | Four words a cell of one ray: the colour its mirror ray reached in the preceding frame's history colour with the air the composite added there, the shares the screen and the open sky answer, how far the ray ran, and the representative's tangent plane, by which the pass's last step answers each pixel from the cells about it, re-aiming each cell's ray along the pixel's own mirror ray (`sdfReflectPixel`), into two words a pixel that views reads (`passes/sdf-views-reflections.hlsli`) |
| The reflected environment | The environment node | A prefiltered map, one lookup a roughness |
| Reconstruction's sample (motion, air) | The views pass's epilogue for the air, the surface pass for motion | One record a render pixel; the air is built (`SdfWorldPackage.SampleAir`), motion is step 5 |

Indirect light is the first input built this way. Before it, 1.6 ms of the
views pass at the stage was the code that read a gather's sixteen corners,
which only the pixels with a gather of their own and the lights the corners
disagree on needed.

### Options weighed

- **A visibility buffer with deferred material evaluation.** The frame's shape
  today. Kept.
- **A lean G-buffer.** The visibility record is 32 bytes and is the G-buffer.
  A light pass of its own, which ran views' stage to the walk and stored what
  the walk added (four words a pixel) for views to read, was built and measured
  slower: the walk cost the same at 128 registers as at 168, and the split ran
  the stage's loads and surface phase twice. Rejected while the walk's cost is
  its visits' own; a composed-surface record that spared the second surface
  phase would cost more traffic than that phase.
- **Indirect light from a world-space cache.** A gather is already valid for
  any receiver within the normal bias on the same plane (`sdf-probe-reuse.hlsli`),
  so the history entry is a world-space cache entry addressed by screen
  position. A hashed table a residency would serve every view and survive
  disocclusion, and removes a history a view. It does not shorten the pass: a
  cell still validates an entry and resolves a slot. It is the memory step for
  nested views, after the coarser lookup, which is built: at the four-pixel cell
  a history allocation is 17 words a cell, about 15 MB at 2560 by 1440, so a
  view's opaque and glass lookups hold about 60 MB in their two allocations
  each. Two constraints shape the table. A view rated below the display renders
  some frames and not others, and today keeps its own entries across them; a
  table swapped once a residency frame would lose them, so the table persists
  and is updated in place. An entry is several words that one lane writes while
  another may read it, in one dispatch or another view's, so a read must prove it
  saw one whole entry (a version word written last and read on both sides of
  the payload, on a coherent buffer), which needs a device leg to qualify.
- **Indirect light at a coarser rate with interpolation.** A cell of four
  pixels a side, each pixel blending the four cells about it by the reuse
  test's weights, quarters the lookup and its storage, and replaces most extra
  slots, since a pixel across an edge from its own cell's representative is
  usually compatible with a neighbour's. A slot is 28 words to blend, where a
  gather was sixteen corners.
- **Merging passes.** The root's placement (eight passes for one view, now
  one) and the filter's light tiles are the two that pay. `views-bins` and the
  pyramid cost under 0.2 ms together.
- **Fewer samples.** Rendering at three quarters and reconstructing is how most
  shipped renderers spend a 1440p frame, and the mechanism exists
  (`renderScale`, the temporal resolve). It is an authored value of the quality
  table, and it does not make a city's lights cheaper. Ruled out for the bar:
  the frame bar is read at the highest quality at native resolution, so the
  RTX 4070's table keeps a scale of one and the budget is met at full rate.
- **A governor.** `WorldDynamicResolution` already moves the render grid inside
  the ceiling's allocation without a rebuild, and no table turns it on. With
  `world.render-scale auto on` at the lobby it held a grid of seven eighths and
  a median interval of one refresh. Its GPU signal holds the views' time to the
  whole display period within a tenth (`WorldDynamicResolution.Deadband`), so
  it rests above the period as readily as below. Ruled out as a pacing guard:
  the frame bar is met by the architecture, never by lowering quality, so no
  table of a bar device turns it on.

### Splitting the shading kernels by phase

Proposed, not built: which kernel it starts with waits on the gallery's per-pass
timings on the RTX 4070. The question is whether a kernel that carries every
phase's live state should become several kernels, each with its phase's state,
handing intermediate records through memory.

What the registers say, from Mesa's ACO compiler (the AMD shader compiler RADV
uses) on RADV, where six waves need at most 168 VGPRs, and from the specialized
kernels a World runs once its programs' specializations land (`puck shaders
specialize --compile --output`, then `kernel-statistics --directory`):
- **`views-shade`** (the binned views kernel) sits at 180 to 187 pre-scheduling
  VGPRs for `cel` and `cel+ink`, so four waves. Its ranged light walk starts
  with 146 VGPRs live and peaks at 187 inside the occluder search. Ablations
  each leave it above 168: the occluder shadow removed gives 176; compose and
  ink removed, 175. The whole walk removed gives 132 to 139.
- **`glass`** sits at 277 with 26 spills in every program. Shading every layer
  with its own light walk, and carrying nothing from the near interface, gives
  236 with no spills, so the near-interface reuse state (`near*` in
  `sdfGlassPixel`) holds every spill.

What occupancy has been measured to buy:
- On RADV, the unsplit views kernel at six waves against four read 15.5 ms
  against 16.7 ms (Moth lab, settled, same clock).
- On the RTX 4070, a light pass of its own (`views-lights`, under Options
  weighed) walked at the same cost at 128 registers as at 168, and the split
  read slower because it ran the stage's loads and surface phase twice.

So more occupancy pays on RDNA, where the walk waits on memory, and did not pay
on that NVIDIA reading.

**`views-shade`: a light pass and a compose pass.** This is the shape already
measured slower on NVIDIA. It changes only if the surface phase stops running
twice, which means storing what the second pass needs:
- the composed albedo, normal and the stamp inputs the compose and ink phases
  read;
- 8 to 16 words a program pixel, against the 4-word light record.

At 2560 by 1440, a word a pixel written and read is about 30 MB a frame, about
0.06 ms of the 4070's bandwidth. Twenty words a pixel is about 1.2 ms, over
the whole of what the extra waves bought on RADV. Not recommended while the
walk's cost is its visits.

**`views-shade`: specialize by what a tile's lights need.** This is the
Puck-native alternative, with no intermediate storage:
- The filter pass already sorts tiles by whether a pixel runs a program
  (`views-bins`). Sort them also by what their light list holds: directional
  lights only, or ranged lights the analytic occluders shadow.
- Each class runs a kernel compiled without the other classes' branches. The
  light walk already splits by side (`SdfLightSidesDirectional`), so a
  directional-only tile's kernel drops the ranged walk, and with it the 146 to
  187 peak.
- It costs compile work, times the classes, on every specialization, which
  the iteration loop pays.
- It buys occupancy only on tiles without occluder-shadowed ranged lights. A
  gallery room's lamps reach most tiles, so this pays only if the timings show
  such tiles are common.

**`glass`: the near interface as its own pass.** The near interface is shaded
by a kernel of its own, which writes the reuse record a pixel. That record is
normal, roughness, wrap, specular, five lit colours, incoming light,
attenuation, linework and analytic occlusion: 22 words, or 12 with the colours
packed as shared-exponent words. A far-layer kernel reads the record, shades
the layers behind, and never holds it through a walk.
- Glass is shaded only in listed glass tiles (`sdfGlassSlots`), so the record
  lives in the glass slot pool beside the sums (`sdfGlassSumWord`), not a
  record for every pixel of the view. Its traffic scales with the glass on
  screen: at a fifth of the screen in glass, 12 words is about 0.15 ms on the
  4070.
- The near kernel holds no reuse state; its peak is the 236 measured without
  it. The far kernel holds no near-layer walk.
- What it costs is a second dispatch over the glass tiles, and each far layer
  re-reading its pixel's record.
- Group-shared memory is no home for the record: glass already uses 8 KB a
  group, which is what fits eight waves on an RDNA compute unit.

**What decides.** The ranking of passes in the gallery on the RTX 4070 at the
frame bar. If `views` leads, the measured evidence says the walk's visits
(their count and their cost) matter more than its registers, and the next
lever is fewer or cheaper visits, not a split. If `glass-shade` leads, the
near-interface pass is the better split: the 39 VGPRs it frees are all of
glass's spills, and its storage is bounded by glass coverage.

### Reconstruction

A still view must stay as sharp and clean as a supersampled image of its eight
jitter phases: edges, plaque text and fine patterns. Three shapes were weighed.

- **The window slimmed to two words a phase.** Exact, but 17 words a pixel, 239
  MiB, and every complete pixel still reads and writes words it does not need.
- **A single history clipped by variance, with a period that follows the render
  scale.** Four words a pixel, but an exponential mean over a periodic jitter
  favours its newest phases, so a still edge pulses on the period, and a clip
  box drawn from one phase's neighbourhood throws away the share of a sub-pixel
  detail the other phases saw. It softens and shimmers exactly the stills the
  window exists for.
- **The window keeping only what varies by phase.** Built. For a stationary
  receiver (validated identity and depth, an unchanged camera) a phase's weight
  is geometric and its coverage and air follow the geometry; only its colour
  follows the light. So a phase is one shared-exponent word of its colour over
  its coverage, its coverage a nibble of the history surface's phases word
  (`frame/sdf-history-surface.hlsli`), and every phase weighs an eighth. The
  mean's coverage is the codes summed, exact, so a covered pixel stays exactly
  covered, and its colour is the phases' coverage times colour, so the two
  agree. A complete window still replaces one phase's term a frame and sums in
  full once a period on its 8 by 8 group's turn, so a still pixel under steady
  light shows the same bits every frame and a light change slides in over a
  period, as before.

What the third gives up, and the reason each is taken: the transport is no
longer accumulated. A pixel's transport is its shown coverage times the air of
the nearest surface its footprint sees, so at a fogged depth edge the near
surface's air covers the whole pixel, stable under the jitter where a gathered
air followed it; a footprint that sees no surface this phase uses the window's
held air word. Weighing phases equally replaces a weight a phase that was the
footprint's Gaussian sum, which differs between phases by up to a fifth. The
feature memory is gone: a complete window holds a sub-pixel detail at its
supersampled share, and during a window's eight-frame fill such a detail pulses
as the clipped resolve shows it. The history colour is now what each pixel
shows, so the composite reads it as the lit image and a temporal view holds no
image of the output extent beside it.

The invariant the stationary path rests on: a pixel reads and writes only its
own window words (`sdfHistoryWindowWord` takes the invocation's id), and keeps
its window only while its history comes from its own pixel; a complete stored
phases word means the frame before showed the window's mean there. The graph's
in-place rule (`ShaderPipelineCompiler.UpdatesInPlace`) refuses a second reader
of the window. Nothing yet enforces the second half beyond the resolve being the
history colour's only writer.

### Lights at a city's scale

The lights table (`SdfLights`), the shadow selection (`WorldShadowAllocator`,
`WorldShadowSelection`) and the resident screens' and emitter faces' face lights
(`SdfWorldTables.Lights`) grow to any count without fixed-width masks:

1. **Lists for the walk.** The filter pass (and the unsplit views kernel in its
   own group) writes each depth-split 8×8 cluster's lights as indices (`SdfLightList`,
   packed into the view's light-index pool after a group prefix sum via
   `Shared/prefix-sum.hlsli`); opaque and glass walks iterate the list directly,
   with glass compacting its 8×8 tile's reaching lights below `frameLightCount`
   (`sdfGlassTileLights`).
2. **Selection ahead of the tiles.** As the host packs `SdfWorldTables.Lights`,
   `SdfLightGrid` bins static and dynamic ranged lights into a bounded 3D CSR
   world grid (`BoxCells3`), keeping directional, slot-carried and wide fill
   lights in a global prefix; each tile tests only the global prefix and the
   cells its boxes meet (`lights-dropped` and `cluster-lights` on
   `sdf.world$views-filter`).
3. **Traced visibility without a bit a light.** Each probe keeps up to
   `SdfMeshIrradianceProbe.TracedLights` (16) nearest traced lights by index
   with a visibility bit each, leaving any reaching light past the list
   unoccluded and counted (`sdf.mesh-gi.traced-lights-overflow`), and each
   lookup slot stores `allWeight` plus up to `SdfViewsProbeListedLights` (12)
   occluded traced lights (`lights-rounded` on `sdf.world$views-probes`)
   ([the light lists decision](illumination.md#5-light-lists-area-lights-and-budgeted-local-shadows)).
4. **Local shadows** (still to build) for spot lights (headlights) from the
   budgeted atlas the same decision describes.

### Nested views by their footprint

A nested view costs its pixels plus a fixed part: a pass a part, each with its
barriers and binds, and the storage each part holds. Three things make the
fixed part larger than it should be. The display stage runs the whole bloom
pyramid for a view a screen films. A view keeps a probe history of its own, so
a view rated to a few frames a second gathers again each time. And the mesh
pass selects from the world's whole draw list. The steps: a nested view's
fragment takes only the parts its row enables; its gathers come from the
residency's cache; and the selection of a view that covers few pixels starts
from the cells its frustum meets.

## The steps

Each step lands with the check that shows it worked, read at the stage standing
and over the route, before and after, in one World session each.

The device fits its budget first, since a frame over it reads as a stall in
whichever pass touches moved memory ([where the memory goes](#where-the-memory-goes)).
The memory plan owns that; this memo's share of it is one step:

- **Windows allocate by octave.** The render grid moves inside the allocation,
  so a window grows without a second graph beside the first. Check: over the
  route the `session` family's `allocated` stays within twice its `peak`.

  The mechanism exists for the main view and does not carry over as it stands.
  A view's graph allocates at its ceiling and records each frame at a grid
  inside it (`IShaderPipelineRenderExtent.CeilingAt`, `FrameAt`), but a view
  whose grid is under its output runs the reconstructing fragment
  (`SdfViewSnapshot.Reconstructs`, `SdfWorldPackage.Fragment`), which upscales
  to the whole output. A window allocated at an octave that way would be
  resampled twice, once up to the octave and once down by its consumer, and
  its output-sized passes would run at up to four times the pixels its glass
  spans. Two shapes avoid that, and the step chooses between them by storage
  held and rebuilds counted over the route:

  1. The native fragment records at the grid into the corner of its
     allocation, and the consumer maps that part of the image, as it already
     maps the part of the glass a fitted image spans (`SdfViewSnapshot.ImageWindow`,
     which `SdfWorldPasses` writes for the sampling view). Every reader of a
     session image's whole extent takes the same mapping: the screen emission
     kernel, which sizes its grid by the image's dimensions, picking and the
     capture path.
  2. Fewer steps an octave for a window's allocation alone
     (`RenderGraphExtent.StepsPerOctave` divides every footprint in sixteen),
     with no grid inside. Two steps cut rebuilds eightfold with no kernel
     change, but a window then renders and holds nearly half as many pixels
     again as its glass spans on average, and over twice as many just past a
     step, which is the cost this memo exists to remove.

  The first is the step. The second is a fallback only if the mapping proves
  unworkable for one of those readers.

The route's report writes a chapter disturbed when the device's memory rose in
it to what the system budgets the process
([the benchmark](benchmark.md#it-plays-as-a-player-takes-it)), so a stall is not read as a
pass's cost. Then the time:

1. **The coarser lookup's time.** The lookup gathers a cell of four pixels a
   side and each pixel blends the four cells about it
   (`sdf-world-views-probes.comp.hlsl`, `sdfProbeBlend`); the records hold
   about 68 MiB at 2560 by 1440 by a reading of 21 MiB at 1280 by 900, and no
   cell shows in the hall or along the walk into it. Check, in the quiet
   window: `views-probes` under 0.8 ms at the stage and moving.
2. **The shadow classes' time.** A receiver's shadow is classified before it is
   filtered ([the reference](../rendering/sdf/reference/shading-ao-shadows.md#shadows),
   `sdfMeshShadowClass`): each layer pair keeps, for every block of 32 texels a
   side, the layer's fitted plane and the least and greatest depth off it over
   the block and the filter's reach about it, which
   `passes/sdf-shadow-blocks.comp.hlsl` reduces after each drawing into the
   pair, and the surface pass reads one record a receiver in place of the
   search's twelve taps and the filter's sixteen wherever the record proves the
   receiver lit or in umbra. The record is a plane's because open ground under
   a slanted sun changes depth across a block by more than any caster stands
   off it, so a plain depth bound never reads it lit. The bounds hold every
   texel within the filter's reach of the block, so one read serves a
   receiver; a whole layer's reduction reads each block's 62 by 62 texels.
   Check, in the quiet window: `surface` under 1.2 ms at the stage; a paused
   still under `world.debug-view shadow` unchanged against a reload with
   `SDF_SURFACE_OMIT_SHADOW_CLASSES` defined; and `world.residency`'s
   `shadows` line, whose `blocks…in…` counts say how many blocks each entry
   reduced in how many dispatches, beside the pass's measured time under a
   turning sun.
3. **A prefiltered environment, if its share is the environment's.** The
   environment node writes the reflected sky, its panels included, at a few
   roughness levels; views takes one lookup. Read first what
   `SDF_VIEWS_OMIT_REFLECTION` removes, since the switch also compiles out the
   slots' reflection read (`sdfViewsReflectionShare`, up to twenty words of
   the probe records) and the lobe's directional albedo. The environment
   itself (`worldEnvironmentReflection`) reads eight words of the map, the
   nine coefficient records and each sky layer's kind and visibility for the
   panel loop, and evaluates one harmonic basis; a prefiltered map replaces
   that with sixteen words at two roughness levels. The map's irradiance
   needs the coefficients the reduction writes after the map, so the planes
   are a second output of the reduction pass (`sdf-sky-environment-reduce`),
   a row of the map a lane, bound as a World table beside the map. A panel's
   edge is then as sharp as a map texel, about three degrees, where views
   evaluates it exactly today, so a sky that authors panels keeps the loop
   for a mirror. Check: `SDF_VIEWS_OMIT_REFLECTION` removes under 0.4 ms.
4. **The reflection pass's time.** `views-reflections` traces one mirror ray a
   2 by 2 block of the render extent where the device table asks for half
   (`reflections { cell: 2 }`), its representative turning through the block's
   pixels, marched through the pyramid pass's nearest-depth chain
   (`frame/sdf-reflection-depth.hlsli`), its hit read as one sample of the
   prefiltered history colour the pass writes first (`frame/sdf-reflection-color.hlsli`);
   its last step then answers each glossy pixel on the representatives' surfaces by
   re-aiming the cells about it along the pixel's own mirror ray and reading the history
   there (`sdfReflectPixel`, one read for the cells that land on one surface), which views
   reads as one two-word answer. What is left: the pyramid's coarse levels rarely
   skip on a floor, whose own nearer pixels fill the cells beside a ray's path,
   so a ray takes some 28 reads; a march that reads its first levels against the
   ray's own receiver, or a pyramid of the farthest depth beside the nearest for a
   bounded thickness, would skip more. Check, in the quiet window:
   `views-reflections` under 0.5 ms in the hall, and its `texels.written` and
   `march.steps` counts.
5. **Motion in the sample record.** The history surface holds three words and
   the window ten ([reconstruction](#reconstruction)); the resolve reads one
   sample's air a pixel and no air in its tile. What is left: each render
   pixel's motion is written where the hit is resolved (the surface pass reads
   the triangle's vertices for its normal), so the resolve reprojects through no
   mesh table: today every output pixel runs `sdfPreviousPoint` and
   `sdfMeshDrawUnmoved` for its nearest-depth tap, about thirty scattered words
   of draw records and poses. Check: `resolve` under 0.7 ms standing and moving
   in the gallery's shots.
6. **One probe cache a residency.** The hashed table above. Check: no view
   holds a probe history; a nested view rated to five frames a second gathers
   only what entered it.
7. **The root's four-seat placement, read.** The placement pass is built and
   read with one seat, where it draws nothing. Its several-source path (four
   seats, a pane beside a view) has not run in a window: no console route
   joins a second seat without devices. Check: the measure lane's four-seat
   route shows each seat's view in its rect with `main$place$1` at one
   dispatch, on both backends.
8. **Glass storage by coverage**, the mesh target as integer words, and one
   published image a frame in flight. The glass is built: its sums, its image
   and the glass lookup's records and history are one pool with a slot for each
   tile the view's glass can cover (`ShaderPipelineCountBasis.GlassTiles`,
   `SdfGlassPool`), and the raster draws with no attachment.
   - The raster claims a tile's slot as it first writes in the tile, each lane
     for itself, so no lane depends on another's broadcast (`sdfGlassClaimTile` in
     `frame/sdf-glass.hlsli`): a wait-free insertion into an open-addressed
     table, walking from the slot the tile's hash names and taking the first
     free one by a compare-exchange of its owner word, so every claimant of one
     tile stops at the same slot, no lane waits on another, and no slot is spent
     but by the tile that owns it. The owner words lie in a dense run before the
     slots' sums, so a walk reads its neighbours from one cache line. The walk is
     bounded at 128 slots (`SdfGlassClaimProbes`), twice the longest run a linear
     walk meets in the largest pool at most half full; a tile it refuses takes a
     refused slot word, which stops every later claimant of it at once, and shows no glass that frame
     (`tiles-unslotted`). A pool of every tile the grid holds names each tile's
     own slot and walks nothing. The tile's slot word names the slot; the clear
     keeps it as the tile's previous slot word, then zeroes the listed tiles'
     owners, runs and slot words; every reader of the pool addresses a pixel
     through the slot word, and a new per-pixel storage joins the pool by its
     count (`SdfWorldPackage.PerGlassSlot`) and its address
     (`sdfGlassSlotPixelWord`), with no change to the claim or the clear.
   - The host bounds, as it prepares each render, the tiles the frame's glass
     can write in: each kept glass draw's box clipped to the near plane and
     bounded in the image (`CameraSnapshot.TryBound`), the parts' tiles united
     at the grid the view last recorded at, which its opaque mesh pass notes
     every frame. The capacity is fitted to twice the bound in steps of a
     sixty-fourth of the grid's tiles (`SdfWorldPackage.GlassPoolFloorDivisor`),
     one step at the least and every tile at the most, grown once the bound
     passes half of it and shrunk once it has stood below a quarter
     for `SdfGlassPool.ShrinkRenders` decisions, about a second. A move rebuilds
     the graph beside the installed one, which keeps rendering and is not held
     (`IShaderPipelineStorageCounter.PreferredRevision`); the new graph carries
     the history and the storages whose size did not change. The first graph is
     fitted to the latest decision, or is one step where none is made, and a view
     whose program loses its glass forgets its decisions. A frame whose glass
     outgrows the installed pool's headroom before the grown graph lands renders
     with only its refused tiles missing glass, a local miss of a frame or two
     rather than a held view.
   - The glass target and depth are gone: the layer list's first entry names the
     nearest visible front face, and the passes after the raster take its
     distance from its triangle's plane along the pixel's ray
     (`frame/sdf-glass-front.hlsli`). The layer key holds a 22-bit distance code
     (four millionths of the distance: 0.04 mm at 10 m), a 22-bit draw and a
     20-bit triangle; a face of a draw past the first four million or a triangle
     past a mesh's first million absorbs but takes no entry. A per-frame dense
     index of the glass draws' faces would lift that limit and is not built.
   - The glass lookup runs a group for each block of four by four tiles the
     glass tiles pass listed (a group's eight by eight cells), from the
     arguments' last record, so it costs the blocks the glass covers. Its
     records and history are numbered by slot (`sdfViewsProbeRecordAt`,
     `sdfProbeHistoryEntryAt`): a cell of a tile no slot holds has no record and
     writes nothing, and the preceding render's entry is found at the slot its
     tile's previous slot word names, an entry another tile wrote there since
     answering as any stale entry does (`passes/sdf-probe-history.hlsli`).
   The mesh target holds the draw and the triangle as floats beside the
   distance and the forward depth, and the two cannot share one word: each runs
   to 2^24 (`SdfMeshRegion.MaxDraws`, `SdfMesh.MaxTriangles`). As two integer words
   with the distance and forward depth taken from the depth attachment, it holds
   half the bytes; the pyramid, the occlusion kernel, the probe lookup and the
   reflection pyramid read the depth there. Check: the fixed class at the
   stage; the bay's glass unchanged in a presented burst turning toward it; and
   `world.counters gpu pass sdf.world$glass-tiles` reading `slots` at about twice
   the glass's tiles, `slots-claimed` at the tiles it wrote in and
   `tiles-unslotted` at zero outside the frames just after
   `world.counters sdf.glass` counts a grow.
9. **Read what the slots give up.** A slot lists at most twelve occluded
    traced lights (`SdfViewsProbeListedLights`), and the pool holds one extra
    slot a cell. The lookup counts the lights rounded and the groups that kept
    no extra (`lights-rounded` and `groups-without-extras` on
    `world.counters gpu pass sdf.world$views-probes`). A slot lists only the
    occluded traced lights that can light a pixel reading it
    (`sdfViewsProbesStoreSlot`). Check: both read zero over the route, or the
    list and the pool grow.

## The invariant the slots rest on

A views kernel reads only its pixel's slot, and a slot holds the answer the
corners would give: its cubes are `sdfMeshProbeCube`'s, its `allWeight` is the
sum of the answering corners' weights (`sdfMeshProbeTotalWeight`), and every
reaching traced light whose visible corner weight (`sdfMeshLightVisibleWeight`)
is less than `allWeight` is in its list with its visible share (`0` when wholly
occluded, `(0, 1)` when the corners disagree), while any unlisted light is
unoccluded (`1`). One function writes a slot (`sdfViewsProbesStoreSlot`) and the
views kernels include no reader of a corner, so a slot cannot disagree with a
second path. The guarantee stops at the two limits the last step counts: a
traced light past a probe's list (`sdf.mesh-gi.traced-lights-overflow`) is
unoccluded at that probe, a slot past `SdfViewsProbeListedLights` rounds a
partially occluded light to seen or unseen (`lights-rounded`), and a group of
cells past the pool reads its representatives' slots.
