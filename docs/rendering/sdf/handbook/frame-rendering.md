# SDF frame rendering

One world frame turns an SDF program into pixels without walking the field per
pixel: the residency bakes the program into meshes, and every view rasterizes
those meshes and shades the rasterized surface. A frame runs a fixed sequence of
compute and graphics passes: the bake's mask and sampling passes while a bake is
pending, the shadow cascades, the mesh raster, the surface and views passes that
shade each view's hits, and the sky and composite passes that finish its image.
The sequence exposes where the GPU work goes, how render-scale tiers trade
resolution for frame budget, and how frames stay in flight without stalling the
whole device.

## Camera bloom

A world opts into optical scatter with `render.bloom { scatter: 0.04, radius: 0.08 }`.
The engine default scatter is zero. A camera program's `bloom` overrides the world;
`scatter` is the redistributed share (0–1), and `radius` is a fraction of the
output's shorter side (0.001–1). The optional `cutoff` defaults to zero. A positive
cutoff softly selects exposed HDR luminance between half and one-and-a-half times
that value; unlike the default linear filter, this selection changes with exposure.

Each optical endpoint filters its complete exposed HDR composite, including glass,
sky and air. High builds six RGBA16F levels from half output resolution; Low builds
five from quarter; Off allocates no pyramid. A thirteen-position filter downfilters,
and normalized 3×3 tents upfilter, all with FP32 arithmetic. Cell-edge reflection
and integration over each destination cell preserve constants and total HDR energy
through odd-sized levels and final placement. Adjacent contributions share a linear
sample; odd resampling ratios can require extra samples. Fractional tent widths
blend whole symmetric integer-width kernels. Radius blends the coarse contribution
continuously across levels and scales tent spacing. The output grid fixes support
while dynamic resolution changes the scene grid. There is no bloom history.
During a shrinking layout transition the source envelope can remain larger than
the placed rect. Placement integrates the complete reducing footprint, including
every overlapping reconstruction basis; its cached tap pairs never limit support.

The view's own `display` pass, the last pass of every view a display shows
(`SdfWorldPackage.WithDisplay`), sharpens the direct image, then combines
`(1 - scatter) * direct + scatter * bloom`, then applies the world's
`render.tone` curve and encodes on the extended sRGB curve; seat views and
filmed cameras take the same pass.
Panes, letterboxes and overlays never enter this filter. Portals, windows, mirror
continuations, sky layers and raw machine/video images are transport and bypass it.
All diagnostics bypass it except `world.debug-view bloom`, which displays the
scatter alone. Screen fidelity fades scatter to zero and removes its pyramid at
full fidelity. CRT material has no separate brightness knee.

A seat takes its lens from the same active program and presented endpoint as its
camera: a seat mode can select a named camera program, and a routed seat inherits the
destination world's render settings. Placement eligibility uses these composed
views. Resolved lens settings are values and allocate no objects each frame.

For on/off evidence, pin exposure with `world.exposure pin` (the first view's current
`EV100`) or `world.exposure pin <ev100>`, which holds every view the session presents
manual with no local adaptation, as a document's `render.exposure.hold` does, without
touching the document or its state; `world.exposure pin off` releases it. Pause the
world with `world.rate pause`, and capture both states at that tick. Record `world.exposure` for each capture. An HDR energy invariant does not
imply equal PNG means after the nonlinear tone curve and encode, and an adapting exposure is a
different input even when the camera has not moved.

The quality preset's `bloom` is Off, Low or High. Each seat independently scales
scatter from zero (accessibility off) to one. `world.bloom` reports effective
values and bypass reasons; its controls are in the [commands reference](../../../reference/commands.md#camera-bloom).
`world.gpu-timing` names each `sdf.world$bloom-down-*` and `bloom-up-*` pass;
`world.counters gpu` exposes their dispatches, storage bytes and written pixels.
The target is 0.3 ms at 1280×900 High on the RTX 4070, judged on both backends and
with presented motion bursts as well as settled images.

## One render pipeline

A world frame has two halves. The scene's shared tables — the program, the
moving transforms, the screens, lights, volumes and mesh draws — live in one
**residency** (`SdfWorldResidency`) per frame source, and the frame first
submits one **upload** that brings those tables up to date and draws the world's shadows. Then every view of
the scene is an instance of the render graph's `sdf.world` package, and its node
records the package's native passes into its own submission, reading the
tables the upload wrote. The passes finish that view's own output image:

```text
   upload (with the world's shadows) → mask → bake → mesh → pyramid → surface → views → sky → composite
```

A view of a program that holds a glass shape runs five more passes between
views and the sky, `glass-clear → glass → glass-tiles → glass-probes → glass-shade`
([glass after the opaque image](#glass-after-the-opaque-image)); any other view
runs the chain as it stands and pays nothing for them.

The render graph plans the view's passes like any other graph: the package
declares them as a fragment (`SdfWorldPackage.NativeFragment`) that the graph
compiler splices into the view's graph, and the planner decides every barrier
between them. `world.counters gpu` reports the upload under the residency
(`sdf:world` for the world's) and each view's passes under its instance, as
`sdf.world$mask` through `sdf.world$composite`. Here is what each pass does;
[the engine README](../../../../src/Puck.SdfVm/README.md) describes the
visibility records the surface pass writes and the later passes read: one per
pixel of each view's render grid, 32 bytes. A view whose render-scale ceiling is
below native puts the full-output `resolve` pass described under
[render scale](#render-scale-tiers-trade-resolution-for-frame-time) between
views and the sky, and a view that reconstructs over time does so at any scale
([temporal reconstruction](#temporal-reconstruction)). The sky and the composite
are described under [the sky once, and a composite last](#the-sky-once-and-a-composite-last).

**mask** and **bake** run only while the residency's bake is pending
([the bake](#the-bake)): `sdf-mesh-bake-mask` writes the instance selection of
each lattice the frame samples, and `sdf-mesh-bake` samples those lattices
through the interpreter (`mapCore`), the frame's one walk of the SDF program. A
frame with no pending bake skips both, so a settled scene evaluates no field on
the GPU at all.

No view draws shadows. A world's shadow entries (`SdfWorldShadows`, [the shadow cascades](#the-shadow-cascades)) are
drawn by its residency's upload, ahead of every view's submission, through `sdf-mesh-shadow.vert.hlsl` into depth
alone, each draw whose box lies in the entry's light box; every view of the world samples the same layers.

The opaque shadow pipelines write depth without a fragment stage.
The entry pass culls back faces on closed, rigid casters whose bounds are
wholly beyond the light's near plane. The glass raster marks the optical tiles
it touches so the next redraw can clear those tiles.

**mesh** (`sdf-mesh.vert.hlsl`, `sdf-mesh.frag.hlsl`) rasterizes the frame's mesh draws, one draw call
each, into the mesh visibility target at the view's extent: per pixel the ray parameter,
the draw plus one, and the triangle, kept nearest by a reversed-Z depth test. The draw plus one and the triangle are
stored as floats, so a region holds at most 2^24 draws and a mesh at most 2^24 triangles, each refused by name past
that. A frame with no mesh draws skips the pass, its target's and depth's barriers included. The target and its depth
attachment, 20 bytes a pixel, are scratch the view's instance allocates with its graph.

**What a raster pass draws.** Each staged draw carries a world box, its mesh's
position bounds through its matrix and carry (`SdfMeshBox`), and every raster
pass skips the draws whose box it cannot show (`SdfMeshCull`): the mesh and
glass passes those wholly outside the view's frustum or past the frame's far
distance, the cascades those outside their light box or whose shadows reach no
receiver the view shows. The tests keep a pixel margin past the temporal jitter,
a thousandth of the near distance before the near plane and the shadow filter's
reach, so the cull changes no pixel; a skinned draw, whose vertices the GPU
places from its members' slots, has no box and is always drawn. Each nested
view culls by its own camera, a portal window by the frustum fitted through its
glass.

The mesh pass then skips what the view's own depth hides
(`SdfMeshOcclusion`). It draws in two phases: first, through a counted indirect
draw, the draws its previous frame found visible and every draw with no box;
then the occlusion kernel (`sdf-mesh-occlusion.comp.hlsl`) builds a pyramid of
the farthest forward depth the first phase wrote (the target's fourth channel).
One group reduces a 16×16 block through four levels. An uncovered pixel
keeps its block open. The kernel tests each surviving box against at most
four blocks. Where a block could show the box, the camera test checks up
to 4×4 smaller blocks that overlap its footprint. For blocks at least 16
pixels across it also checks whether any ray in each smaller block could
reach the box's near faces before the depth limit. This keeps a gap
beside a wall or a sloping face from admitting a whole draw.
The kernel keeps the verdict as the next
frame's visible set and writes the second phase's draws, the visible ones the
first phase missed, which draw over the first's target and depth. Together the
phases draw everything a pixel shows in the frame it shows it. Each phase keeps
the staged draw order and glass never occludes. A run of plain draws of one
mesh level, adjacent in that order, draws as one instanced command, its
instances reading their own draws' identities where the compaction wrote them
(`SdfMeshInstancedFlag`), so a phase submits a command a run rather than a
draw; `world.counters sdf.residency` reads the commands drawn and folded
(`mesh.commands`, `mesh.folded`) wherever a stage's counts come back. The far cascade uses the same
entry-depth phases in light space, after camera-depth receiver selection;
its exit and optical lists never use entry-depth occlusion.
`world.cull camera` keeps camera occlusion and box-only cascades,
`world.cull frustum` keeps the box cull alone, `world.cull off` draws every
draw, and `gpu.vertices` counts the vertices each pass's draws ask for, the
GPU's indirect draws included.

**pyramid** (`sdf-mesh-pyramid.comp.hlsl`) reduces the mesh target into the
depth pyramid the surface pass's occlusion reads (`frame/sdf-mesh-pyramid.hlsli`):
levels one to four, each texel standing for its block by one actual pixel of
it, whose ray parameter and coordinate it holds, the pixel chosen on a rotated
grid that turns with the occlusion's pattern step. One invocation a level-one
texel writes every level its pixel represents, so no level reads another. The
levels lie in 8×8 tiles in one buffer, two words a texel. A frame with no mesh
draws skips the pass.

**surface** (`sdf-world-surface.comp.hlsl`) calls no field query. It writes
every pixel's whole visibility record from the mesh target, misses included:
the ray parameter, identity, material, triangle and the draw's frame slot; the
normal at the hit point (the vertex normals interpolated when the mesh carries
them, carried to world space by the draw's inverse-transpose normal matrix so a
nonuniform scale keeps them perpendicular to the surface; the face normal
otherwise), turned toward the camera and clamped so a grazing ray never sees it
lean away; a screen-space ambient occlusion, eight taps over the disk the
occlusion radius projects to, each rebuilding the surface point its pixel's ray
reached, from the mesh target within sixteen pixels and past that from the
pyramid level whose blocks are an eighth of its reach across, and occluding by its elevation above the hit's
tangent plane, so a plane never occludes itself; and the stable shadow slots'
visibility into the K word, a percentage-closer soft shadow from the first
cascade holding the point: a blocker search sizes the penumbra from the light's
penumbra slope and the gap to the blockers, and a filter of that width answers,
each tap against the receiver's own plane from the hit triangle's normal
([soft shadows](lighting-and-shading.md#soft-shadows-cascades-and-a-penumbra-filter)).
Each 16×16 group stores all of a record but its lighting first, then answers
the occlusion and each shadow as jobs at the quality's rates: a representative
hit a cell answers for the cell, a pixel whose cell's representative does not
lie on its surface answers alone, and the jobs run compacted onto the group's
lanes a kind to a wave ([ambient occlusion and shadows](../reference/shading-ao-shadows.md)).
The occlusion and each shadow are one tap pattern's estimate per pixel: each
pixel turns and spaces its taps (the occlusion's spiral, the shadow's blocker
search and filter disks) by its cell of a 4×4 ordered-dither tile
(`sdfMeshPattern`). A temporal view moves every pixel two cells along the tile at
each sample of its period and steps the pattern within the tile's strata, so each
pixel's history averages eight rotations wherever views' filter keeps only part
of its window (beside a crease or a silhouette), and views filters them.

The surface record also carries mean curvature for edge weathering. Half the
surface divergence of the interpolated unit vertex normals estimates it in
inverse world units, using the triangle's world-space barycentric gradients.
This reuses the three normal reads, with no field query or adjacent pixel
sample. Its sign follows the authored outward normal, independent of the
camera-facing shading normal. Flat normals give zero; collapsed and nearly
collinear triangles also return zero. It describes the baked normal field,
so a bevel missing from those normals cannot contribute curvature.

**views** (`sdf-world-views.comp.hlsl`) calls no field query either. It reads
each record and computes materials (the draw's palette entry), lighting, the irradiance volume's
indirect light and the bounded volumes. Before shading, each 8×8 group gathers
its pixels' records with a two-pixel apron into group-shared memory, and each
pixel averages the surface pass's occlusion and K over the 4×4 window around it
(`sdfViewsFilter`), which holds each of the tile's sixteen patterns once, so the
per-pixel noise cancels to one smooth estimate with or without temporal
reconstruction. A neighbor joins the average only while its surface point lies
within two pixel footprints of the pixel's tangent plane, so neither crosses a
depth edge or a silhouette. `world.debug-view ao` shows the filtered occlusion
and `world.debug-view shadow` the key light's visibility as its light walk
answers it ([lighting and shading](lighting-and-shading.md) reads its colours). A
view whose quality (`SdfViewSnapshot.Quality`) turns ambient occlusion or soft
shadows off reads none of the record's occlusion or K; quality is each view's,
so views of one frame render at different cost.

Every in-extent record is the frame's own: the surface and views passes
dispatch one 8×8 group per block of the render grid, with no culled region and
no indirect arguments.

No pass assembles views. Each view's output is its instance's own image, sized
to its output extent. Reduced views reconstruct their current color in `resolve`
before the render graph's `place` pass puts that output in its seat rect. In split screen each view is an instance of its own (`world`,
`world$2`, and so on) over the one residency, so the graph schedules and places
the seats the same way it places panes.

## A cadence per pass

Each pass has a signature for the inputs it reads. Private fragment resources
retain their last queued writes across frame slots. A pass stands only while
its signature, extent and retained inputs and outputs remain valid. A standing
pass records no dispatch or barrier and its counter row reads `standing`;
the next executing reader follows the last actual access through the existing
resource tracker. A disabled optional pass reads `skipped` instead.

Camera-only cloud drift, twinkle, gradient colour and moving bounded media change
only `sky` and `composite`. Fog density, light colour and the ambient/reflection
gains also change `views` and `resolve` when present. A lighting-visible sky edit
refreshes the shared environment at the irradiance threshold described in
[The environment map](#the-environment-map); the submitted map's
revision also changes those lighting passes. Lighting-visible panels affect
analytic reflections directly, so their edits change lighting passes even below
the map's threshold. A selected shadow direction adds the cascades and `surface`;
a camera change renders every active pass of its view. A sky layer that
samples a screen (a panorama, a textured disc) runs `sky` and `composite` every
frame, since the screen's image changes in place where no signature sees it;
the raster and surface passes still stand. The bake's passes record whenever
they run. `world.lighting` reports each keyed value's change class, including
fields keyed through a section.

A moving draw renders only the passes that can show it. Each raster pass of a
view has a motion scope (`SdfMotionScope`): the cull it draws under and a
revision that moves when a draw that cull keeps changes. The mesh pass's scope
also signs the passes that shade what it drew, the glass pass's the glass passes,
and each shadow cascade has its own, under its caster cull. So a body walking
behind the camera leaves the view's mesh pass standing, and re-renders a cascade
only where its shadow can fall on something the view shows. The tables judge every
staged change against every scope (`SdfWorldTables.ObserveMotion`):

- a draw record, by the box it held before the change and the box it holds after,
  the same boxes every pass selects the draw by;
- a skinned draw, whose members move without its record changing, by a host bound
  of its mesh under the frame's transforms (`SdfMeshBox.TryOfSkin`);
- a light, a medium or a paint that rides a transform slot, by the box it reaches
  under the slot's pose before and after, against the scopes that shade (a
  cascade holds depths alone);
- a previous table seeded whole, or a view's pose overlay row, against every
  scope they can reach.

`world.residency` prints each scope with why its revision last moved, naming the
draw row and its box or the slot and its reader, and `world.counters sdf.cadence`
counts the scopes held and those a staging moved. A scope's cull is the one its
pass last recorded under; before a pass has recorded, its scope keeps every draw.

Temporal sampling renders the geometry again while a sample is owed. Once
lit history converges, visual edits leave its sample count and ring standing.
A view's history follows its own scope's poses, so motion the view cannot show
neither resamples it nor resets it. A shadow cascade is drawn from its light's
camera and stands through the view's jitter samples.
`world.cadence off` forces active passes to render for measurement, and
`world.counters render.record` counts the passes each frame recorded, left
standing and skipped.

The cadence also rates changing work by its size on screen (`world.rates`,
`SdfUpdateRates`), presentation only and only where the drop is barely
perceptible (`SdfUpdateRateTiers`). Each tier is a floor: the item updates at
least that many times a second of presentation time, whatever the frames' pace.
The far cascade stands between refreshes at least 30 times a second
([the shadow cascades](#the-shadow-cascades)); a nested portal or session uses the refresh rate its quality row assigns to its display share. A zero rate holds a seeded image ([views](motion-and-views.md)). A screen source refreshes at least 30 times a second once the screen stands at or below its image's height
on the display and 15 at or below half of it (`RenderGraphRefresh.AtLeast` on
`RenderGraphFootprint.Refresh`, which the scheduler honours as it does a root's
refresh, the most frequent demand winning); and a body's pose evaluation runs
at least 30, 15, 10 or 5 times a second at or below that many pixels per metre
(`SdfUpdateRateTiers.Tiers`), its root followed every frame and its parts riding the root rigidly between
packs (`WorldCreationInstances.Rates`). A placed creation's animation decides
through the same function: it holds while no view, shadow cascade or reader of
its parts may show it, and takes the reduced tiers while visible only where its
author allows them (the creation's `behavior.reducedRateAtDistance`; the
standard's wind meadow tiles do), updating every frame otherwise. Part speed is
measured relative to the root across each pair of consecutive full packs (each
part's centre travel plus the chord its reach sweeps by its turn,
`WorldCreationInstances.MeasurePartSpeed`), updating every frame until the first
measurement. A placed creation keeps the fastest seen. A body keeps its latest:
at rest (its root and the inputs its rig reads unchanged since its last pose) it
takes the tier that speed allows, no faster than its creation's
`behavior.restRate`; moving, the tier sized for a stride's swing
(`SdfUpdateRateTiers.BodyPartSpeed`) or its fastest measured speed since it
started, whichever is faster; and on the frame it starts moving it poses in full
whatever its tier, so a stride never starts on a held pose. The
machine behind a rated screen and the simulation behind a rated body run at
full rate. Each tier bounds the step a held update jumps by on screen to two
pixels for the speed it is sized for. `world.rates` lists bodies as
`body:<index>` and placed creations as `placement:<id>`, and counts both.

Every lever decides its holds through one function, `PresentationRate.Holds`:
an item updates on the first frame where waiting one more frame, estimated from
the latest frame's span (`FrameContext.FrameDeltaTicks`), would pass its
period. On a fixed signal (`FrameContext.GridHertz`, the signal's rate, or the
tick rate under lockstep) the period is the most whole refreshes that keep the
tier, so 75 Hz updates the 30 Hz tier every second refresh (37.5 Hz) and 144 Hz
every fourth (36 Hz); off a grid, on a variable-refresh display, it is the
tier's own period with a millisecond's slack for the jitter of a sampled frame
time (`PresentationRate.ToleranceSeconds`), and a frame slower than the pacing
target shortens the hold rather than the rate. While the latest frame spans
within a quarter of one pacing step the frames count as whole steps of the
pacing rate, as a fixed signal's do, so timer jitter never moves an item's
frame within its period. No estimate foresees a frame
that comes later than the one before it, so an interval can pass its period by
that frame's surprise. The scheduler measures a floor footprint's time since the
producer's latest render on the frame's presentation clock
(`RenderGraphFrame.PresentedTicks`), and never holds an instance whose latest
render did not show its frame (`RenderGraphFrame.Stale`), so a window waiting on
its bake renders through frames that present no new time. A cap
(`RenderGraphRefresh.AtMost`, a source's own rate) is counted in presented
frames and rounded up instead. `world.counters sdf.rates` counts what each
lever held, and `world.rates` prints the presentation rate, each tier's period
and each lever's longest interval between updates over the last one to two
seconds, in milliseconds (`SdfUpdateRateIntervals`): a reading within a
millisecond of the period is the floor holding. The bodies, the views and the
screens that take a tier together do not share one frame of its period: every
other one takes half the period as a lead (`PresentationPhases`), renders that
much early once and keeps the period from there, and the lead is not counted
on a step's frame, so the early render lands on another frame that runs no
step. A producer keeps its lead until the render it asks for
(`RenderGraphInstanceSchedule.Led`), so a screen with no new tick to show moves
on a later one. `world.rates` prints each lever's `burst`, the most rated
views and screens one frame updated over the same window.

## What each pass costs

The passes scale with different things. The bake's kernels are no pass of
the frame: they run as the residency's background GPU work, by each job's
measured timestamps, and only while a bake is pending ([the bake](#the-bake)).
Background work takes the share of the GPU's time the frame's own work leaves
free (`SdfGpuWorkBudget.Share`): each frame the presentation hands the budget
the display's period and the GPU time every node of the render graph took, read
from their timestamps (`WorldBackgroundAllowance`), each residency hands it the
GPU time of its frame upload (copies, still and pose kernels and the shadow
layers, `SdfGpuWorkBudget.Uploaded`), and the share follows what the two
together leave of the period short of a tenth, between half a millisecond a
period (`SdfGpuWorkBudget.LeastFrameSeconds`) and `SdfGpuWork.GpuShare`. It
falls at once when the frame needs more and climbs back by steps. Background
jobs are timed apart from the frame, so they never push their own share down,
and dynamic resolution, which reads the same views, moves the render grid only
once their passes alone overrun the period. A World with no display period or
no timestamps keeps the fixed share and says why: `world.residency`'s
`work-budget` line prints the live share, one frame's allowance, the frame's
GPU time it read (`follows:frame`, or the reason it read none), and the GPU
time it granted beside what the jobs were charged. The queue runs every
background job whole before the frame submitted after it, so the jobs queued
ahead of one frame together fit one frame's allowance: each take is handed what
is left of `SdfGpuWorkBudget.FrameAllowanceSeconds` after the charged jobs
still in flight on the queue, whichever residency's service submitted them
(`SdfGpuWorkBudget.AllowanceOf`, an `SdfGpuWorkAllowance`), and a client takes
no job priced past it, however little is queued, deciding before it takes
anything. A client whose job waits for room keeps its turn in its service, so
the bake's batches, cut to whatever is left, do not starve the irradiance
volume's queries, which the coordinator cuts to the whole allowance. A bake
job prices each lattice's samples by the compiled instruction spans selected
for its field. When the first lattice costs more than the allowance, the
bake submits a sample window and sizes each remaining window to the allowance
at its next take. Contouring reads the reassembled lattice. The first service
whose indivisible work does not fit what is left (one sample costlier than the
allowance) holds the presentation's budget (`SdfGpuWorkBudget.Hold`, `holds:`
and `holding:` on the `work-budget` line): every other budgeted job waits, so
the queue drains for it, and the credit banks the job's price at the share's
rate before it runs alone, so such work costs frames at the share's pace and
no faster. Each client
cuts jobs at its measured rate (`SdfGpuWorkRate`), whose mean-following kinds
fit a job's time as a fixed part a dispatch plus a part for each feature it
holds, by an outlier-resistant decayed least-squares fit
(`RobustDecayedRegression`). The bake's features are its taps and the
instructions its lattices' instance masks leave them to walk; the fit's ratio
of the two is the walk's setup the take prices lattices by
(`BakePrice.Setup`), and the bake keeps the fit's measurements in its store
as a warm prior for the next run on the same bake kernel. The
`work-budget` line prints what is queued (`queued:`), and the
`gpu-work` line counts the steps the spent allowance held (`deadline-holds`),
the budgeted jobs measured past what they were taken to fit (`over-allowance`),
the jobs a client handed over past what was left while work was queued
(`over-deadline`, a client defect), and names the longest (`most-job`).
`estimate-error` gives each client's measured job count, underestimate count,
the geometric mean of the factor each estimate missed by, the furthest
underestimate (`most-under`) and overestimate (`most-over`) among jobs
estimated at a microsecond or more, and the jobs estimated under it (`tiny`)
with the least time one of them measured. The
`frames-behind` field counts the claim that background work never costs a
frame: from each job's span and each frame's on the queue's timestamp clock, the
frames background work ran directly ahead of or between the submissions of
(`behind`), and those for which that work and the frame's own GPU time exceed
the display's period (`missed`, an upper bound, since the clock does not show
when the frame reached the queue). A frame the graph
withholds (`SdfWorldResidency.FrameWithheld`: a locked tick completing its
meshes, or a frame held for its lighting) queues nothing behind the work: its
staging drives the jobs outside the share (`SdfGpuWork.Drive`, and its
top-of-frame pump takes them unmetered too), the view's
image waits until the hold ends (`IRenderGraphPackageFactory.WaitingOf` and
`WithheldOf`), and the same line
counts the drives and where their wall time went.

An arrival's bake work (a boot's, a world reached through a portal, a form
edit's) is frame work the frame owes, not optional background work: a lattice
of a group that draws nothing yet, or of the first detail an arrival bakes over
the floor it landed first (`SdfMeshPathBake.OwedGroups`), is taken first on each budgeted step
(`ISdfGpuWorkClient.TryTakeOwed`) under its own allowance
(`SdfGpuWorkBudget.OwedAllowance`), which presentation governs. Each frame's
reading raises it by a twentieth of the period while frames present on time,
and halves it at once when a frame misses a refresh with owed work queued in
the last three frames, or when a frame is judged missed behind background work.
After a fall it holds for eight readings. Its floor is what the frames' own
GPU time leaves of the period short of a tenth, at most `SdfGpuWork.GpuShare`
of the period and at least one millisecond (`SdfGpuWorkBudget.OwedFloorOf`),
and it never rises past the period short of a tenth less the frames' own GPU
time at the adapter's highest clock (`SdfGpuWorkBudget.OwedCeilingOf`). While
the frames' own work, uploads included, is over the period
(`over-period:yes`), floor and ceiling both stand at that millisecond: a walk
owes work for as long as it reaches somewhere new, so a floor that ignored the
frame would take its share from every frame of the walk. Optional work keeps the
same millisecond a period however full the frame is
(`SdfGpuWorkBudget.LeastFrameSeconds`), which is what lets a view that stands
over its period finish its lighting's history fill. An owed job must fit the owed allowance even with nothing queued; one past
it (a lattice that never splits) holds the budget, and runs whole once the queue
has drained and the owed credit, which accrues at the owed allowance's rate of
wall time and which every owed job debits, has banked its price. So such a unit
costs frames at most at the owed allowance's pace, and its first detail lands
later by its price over that rate. The frames' GPU time is scaled by the
clock share `WorldGpuTiming.ClockShare` reads, because a GPU the light load
lets down-clock stretches every timestamp. Owed jobs join the same queue, so
the ordinary jobs behind them still fit the frame allowance less everything
queued, and they never draw on the credit, so landing and lighting keep their
share beside them. The `work-budget` line prints the frames' `interval`, the
`owed-allowance`, its `owed-ceiling`, the `clock-share`, the `owed-falls`, the
`missed-refreshes` the readings saw, the owed jobs' count and GPU time and the
`owed-credit`, and
the `gpu-work` line counts `owed-jobs`. The three cascades and `mesh`
scale with the triangles drawn and the fragments they cover. `surface` and
`views` scale with the render grid's pixels: every pixel runs the same fixed
occlusion and shadow filter taps, and a hit pixel's lighting scales with the
lights and volumes it reads. `composite` scales with the output's pixels and
`sky` with the uncovered ones. In a view with glass, `glass` scales with the
glass draws' fragments (every face of each, front and back), and the other glass
passes with the 8 by 8 tiles of the render grid those fragments touched, which
the raster marks in the glass tiles (`frame/sdf-glass-tiles.hlsli`) and the `glass-tiles` pass lists in tile order:
`glass-shade` runs a group a listed tile, dispatched indirectly from the count,
with a refracted read, up to eight for a frosted pane, for every pixel glass
covers, and `glass-clear` zeroes only the sums of the tiles the previous raster
listed. The sky, the resolve and the composite read the glass image only in the
tiles that show glass and the lit image views wrote everywhere else, so nothing
copies the image.

Each pass exposes `gpu.shapes.evaluated` beside `gpu.march.steps`; on the
baked-mesh path only `bake` evaluates shapes, so a settled frame counts none.

## Render-scale tiers trade resolution for frame time

When the shading epilogue is the cost and you need the frame to fit a tighter
budget, the lever is to render a view at *reduced* resolution and upsample it
afterwards. Each view carries a `RenderScale` ceiling inside its output extent.
The graph keeps the view's footprint at its native rect size, and an authored
camera or session resolution stays exact even when its reader shrinks. The
camera aspect uses that authored width and height from the first frame.

The ceiling alone decides which passes a view runs and what it allocates.
Traversal and shading use the current render grid inside the ceiling's
allocation (`SdfViewSnapshot.ResolvedRenderScale`, bounded by the ceiling). A
smaller current grid changes dispatch dimensions and the visibility stride and
nothing else: no target is reallocated and no graph is rebuilt, so the grid can
move every frame. A layout transition's dip moves only this grid. The shaded
color at the render grid is one retained allocation that every frame slot
shares. The final `resolve` pass writes full-output color with the same
bilinear and clamped Catmull-Rom filter as `place`; coverage remains the
color's alpha. A spatial resolve writes nothing beside the color; the temporal
resolve keeps a per-pixel surface (ray distance and identity) at the output
extent as its history.

The view's output has the extent the render graph schedules for it, which is its
rect's native extent quantized to the scheduler's steps. `place` copies that
output where it equals the rect's pixel extent, as it does for a whole-display
view or one half of an even display. Otherwise `place` resamples it into the rect, so a reduced
view in such a rect is filtered twice: once by `resolve` and again by `place`. A
lone whole-display view can stand directly, including at a reduced internal
render scale.

A view's camera maps the image in normalized coordinates, so the aspect it
projects is the aspect of the rect it was composed for, never of the grid it is
traversed on. A reduced grid, a transition's dip or an output still at its
previous extent while a resize builds changes only how densely the view samples
that rect, and `place` stretches the output back into it. The one image shown at
its own extent is the root's, which the host presents as the display: a display
resize composes the cameras for the new extent at once, so until the root's graph
installs that extent the root presents its last image and a capture waits for
the first frame at it
([loading and installing](../../../reference/shaders.md#loading-and-installing)).

A view whose ceiling is native and whose quality does not ask for temporal
reconstruction keeps the eleven-pass native fragment and writes its output
directly. It allocates no resolve resources and ignores the current
grid, so a layout transition does not dip it. A changed ceiling rebuilds the
view's graph beside the installed one, which presents its last image until the
replacement installs. A reduced view adds one output-sized dispatch; its memory
account includes the output beside the render ceiling, and its scheduling price
sums the passes' current grids.
Render scale is *presentation only*: it never touches simulation state, and which
tier a view uses is a host decision, not baked into the content. In `Puck.World`,
`world.render-scale [view]` sets a view's ceiling, with the world's default
applying to every player view and a camera or session view keeping its native
extent until a lever or a `views.quality` row names it, and
`world.upscale-sharpness` sets the reconstruction blend.

### Dynamic resolution

With dynamic resolution on (`world.render-scale [view] auto`), one policy,
`WorldDynamicResolution`, moves a view's render grid each frame between the
view's floor and its render-scale ceiling. Every view owns its own controller,
with its own history and a load source that reads only that view's submissions;
`auto` without a view applies to the world's own player views (`world`,
`world$2` on). A camera or session view runs a controller of its own only when
a lever names it; otherwise it follows the frame's, rendering the share of its
ceiling the world's own view renders of its own, down to its own floor.
`world.render-scale [view] pin <scale>` holds a view's grid instead, as a
session pin that no load moves and that enters neither a save nor a replay;
`auto` releases it, and the policy resumes from the pinned grid within one step.
The grid is
`SdfViewSnapshot.ResolvedRenderScale`, the same grid a layout transition dips,
so the two compose; it moves inside the allocation the ceiling sized, so no
frame reallocates, rebuilds or resets history. A view at a native ceiling
reconstructs nothing, so while dynamic resolution is on a native tier
allocates its views at three-quarter.

Each fresh load sample moves the grid through one response: within 10% of its
budget the grid holds, and outside it the grid moves toward the scale whose
area meets the budget by at most a sixteenth of itself down or a thirty-second
up. The sample is the view's GPU frame time, from the same pass timestamps
`world.gpu-timing` reads. A camera or session view is held to the display
period. The world's own view answers for the whole frame: its budget is what
the period leaves it (`WorldDynamicResolution.BudgetOf`), the period less a
sixteenth of it and less the GPU time the frame spends outside that view, which
is the frame's whole GPU time as the background budget measures it
(`SdfGpuWorkBudget.FrameSeconds`: every view's renders and the residencies'
uploads, the shadows among them) less the view's own mean, set so the top of
the 10% band meets it. `world.render-scale` echoes the view's mean load and
budget as `load-ms` and `budget-ms`. A present-paced swapchain
reports every kept present as exactly its period, so only the GPU's time shows
the headroom to raise the grid again. A device that times nothing falls back to
the present interval. Without either timing source or a known display period,
the grid holds its last scale (the ceiling on first use), reported as
`signal=unavailable`. An offscreen host has no display deadline to recover;
bake march counts do not measure the rasterized frame's load. GPU counters
remain diagnostics, separate from the controller's timing signal.

A sample counts only at the grid the views render now. Each view's node
records the quantized grid of every submission it renders, and a reading,
summed over each view's renders not read before, names their common grid; a
reading from another grid, such as one read back after the grid moved, is not
a sample, and a view standing on a render already read adds nothing. While a
standing view still owes a readback, the runtime polls its completed counters
and timestamps each frame, so its final submission becomes readable when its
fence signals; a view that owes nothing is not polled at all. A present
interval names no frame, so each view's node also keeps a summary of every
render completed since it was last read, and an interval counts only when every
view's summary names the current grid. A view removed from the graph hands its
completed renders to the runtime first, so a render it finished before leaving
still counts in the next read; the runtime keeps them only for the views the
controller reads, never for a pane or a source. Render completion fences survive an install's
counter invalidation; device loss drops renders whose completion is
unobserved. When the budget lies between two
adjacent grids, the controller settles on the cheaper one rather than
alternating: a sample over the budget marks its grid, and the grid rises onto
the mark only once a sample, compared exactly against the budget, predicts it
within the budget.

## The sky once, and a composite last

Views shades only the pixels a surface covers. It writes the **lit image**: each
pixel's shaded color premultiplied by its **coverage**, with the coverage in the
alpha, which is one for a hit and zero for a miss; a rasterized silhouette has no
partial coverage. The color has already passed through the atmosphere
between the camera and the hit (see [surface transport](#surface-transport)). In a
reduced or temporal view the resolve reconstructs the
lit image, coverage with color, and each pixel's surface transport at the output
extent.

The sky is an open stack of up to eight layers that compose in their authored
order, each by its blend (`over`, `add`, `multiply`, `screen`), a kind as often
as authored. A kind is a parameter record and one module under `Sdf/sky/kinds/`,
registered in the generated kind table the kernels switch on, so adding one
touches no pass. The stack is cut into **runs** without reordering it: a maximal
sequence of consecutive **field** layers (gradient, clouds, aurora, noise,
pattern, panorama) is one field run, and the **point** layers between them
(stars, a body's disc, an infinity view) are evaluated one by one. An infinity view (`view`, another
world, and `far`, only named prototypes of this one) is a second `sdf.world` instance whose image the layer samples
at the tangent each pixel's direction has on the viewer's basis, inside the rectangle of the camera plane the layer's
cone covers; before the instance has an image the layer draws its fallback colour, and either way a pixel counts a
shown texel in the layer's detail row, which demands the instance's next frame.
A `far` instance publishes only geometry: premultiplied color and coverage in
alpha, with no background sky or air on uncovered rays. Its covered surface
still takes the normal atmosphere and bounded media. The consuming layer filters
color and coverage together, then unpremultiplies before the existing layer blend
applies coverage once. Another world's whole view remains opaque.
The binder reads the authority's existing named-layer observation and gives each
planned layer one scene and residency. Each consuming camera fits its own output
after its frame's cameras and sky quality resolve; a second camera shares the
scene and the original nesting/cap decision. The shown world's physical screens
use the existing nested-screen sources and session admission. An unavailable
observation keeps its fitted fallback without publishing an unresolved graph
dependency. Only a completed, executed composite changes visibility demand;
standing frames retain it. Each sky recorder binds eight fitted records
(40 `float4` values, 640 bytes) beside eight images, indexed by packed layer
ordinal rather than an authored screen number.
Each distinct layer label keeps its own counter row across live edits and reloads;
retired labels retain their identities until the composition is disposed. The
existing counter buffers grow after their frame slots complete, and their actual
allocation and readback bytes remain counted. Every blend is affine in the
color beneath it, so a field run is summarized exactly as one per-channel scale
and offset, and the runs compose as the stack does (`SdfSkyRuns`, held by
`SkyRunCompositionLawTests`). Each layer carries its own opacity, mask (an
elevation band or a cone), transform, clock, visibility (the camera, the lighting
or both) and the lowest quality tier it draws at; the sky frame turns every layer
but a disc.

- The `sky` pass (`passes/sdf-sky-runs.comp.hlsl`) evaluates the field runs on
  the render grid, and only where the pixel or one of its eight neighbours is not
  wholly covered by the color views wrote: the lowest field run's offset, then at
  most two upper field runs' scales and offsets packed six half floats a run,
  the base's alpha marking the texels it evaluated. A pixel covered with all its
  neighbours evaluates no field runs, and each layer evaluated counts one
  `gpu.sky.evaluations` in its own detail row. A reduced view's sky therefore
  costs its render grid's uncovered pixels, not its output's. A group of texels
  reads the coverage of each render pixel under it and its border once, rather
  than once for each texel whose border reaches it.
- The `composite` pass (`passes/sdf-composite.comp.hlsl`) writes the view's
  color. It adds each [atmosphere](#the-atmosphere) kind's glow, its in-scatter
  colour scaled by the surface transport's weight for it, reading the sky the
  fog and the haze in-scatter, the sky the lighting sees, from the residency's
  [environment map](#the-environment-map) rather than evaluating it, so the
  atmosphere counts no sky layer's evaluation; each kind it evaluates at a pixel
  counts one `gpu.sky.evaluations` in the `atmosphere` detail row, and a zero
  weight evaluates nothing. Where the coverage is below one it composes the
  stack beneath the lit image in its authored order: each field run's summary
  filtered from the texels the sky evaluated (or every field layer evaluated in
  place, and counted, where it evaluated none beside the pixel), and each point
  layer evaluated at the pixel so it stays sharp, passes them through the haze
  and the medium to the far distance, then puts the lit image over them by its
  coverage, so a silhouette blends toward the full sky at its pixel. The bounded
  media integrate last, over each share of the pixel separately: the surface
  share up to the surface transport's distance, and the sky share up to the far
  distance. Each group of 8×8 pixels first keeps only the volumes whose bounding
  sphere meets the cone of its rays within the farthest span any of its pixels
  composites over (`sdfVolumeTileCull`), so a medium behind every surface the
  group shows costs it nothing; a pixel tests each kept volume's sphere before its
  box, and a wave integrates each volume its lanes chose in turn, reading the
  volume's record once for the wave rather than holding it in every lane's
  registers.
- The composite's recorder first dispatches the particle kernel
  (`passes/sdf-particles.comp.hlsl`) while the frame carries a live emitter
  (`render.particles`, `SdfParticleEmitter`). A particle is generated, never
  stored: its place is a closed form of its emitter's seed, its index and the
  emitter's drift at the presented tick, which the recorder writes into the
  pass block (`SdfWorldPackage.ParticleDrift`), so the frame's sampled table
  stands while the particles move. Each invocation places one particle about
  the view, lights it (the sky's radiance overhead, the air's directional
  lights and the point lights of its light-grid cell, none shadowed), takes
  the light it returns from its emitter's program's `particle` phase where the
  emitter names one (`sdfParticleLight`), else from the engine's response, each
  texel holding the particle for its width's share of the streak's length;
  walks its streak a texel at a time, drops the steps behind the composed surface,
  and adds the rest to the particle light: a fixed-point buffer of one or two
  output pixels a texel (the view's quality tier, `particles.lightTexel`),
  which the composite adds before the exposure. The tier's budget
  (`particles.budget`) bounds the particles a view's emitters share out. The form
  bands' motes write the same buffer. An anchored emitter's cell stands at
  its own world position instead of about the view, and one that accelerates
  moves each particle across the cell from rest, as a thing let fall. A
  particle of an emitter that lands (`lands { texels }`) and stands behind the
  surface its pixel shows walks its path back across the view's depth
  (`sdfParticleLanded`): the first place it stood in front of that surface,
  halved toward the crossing, is where it landed, and the time back to it is
  the burst's age. A crossing where the particle stands far behind the surface
  (an edge it falls past) is no landing, and a walk that finds it nowhere in
  front draws nothing. Its streak ends at the landing, and the burst leaves
  along the normal of the pixel's visibility record. A landing no view can
  see throws no burst anyone could see.
- A particle's place is exact. Its speed is the emitter's plus one of 256
  steps of its spread, so after `n` whole crossings of its cell and a share
  `φ` of one more it stands at `home + (n + φ)(1 + m/256)` cells, with `n`
  known only modulo 65,536; the host integrates the drift at the presented
  tick with `PresentedTick.Integrate`, whose rounding does not grow with the
  run. Each crossing of the emitter's fastest axis takes a new place on the
  other two. With no emitter nothing is drawn, and an emitter's defaults are
  a white unlit disc of one unit that does not move. A view's budget is shared
  out by need: an emitter that wants no more than an even share of what is
  left takes what it wants and the rest split the remainder, and one held to
  less keeps its density in a smaller cell or, anchored, keeps its cell at a
  lower density.
- Behind glass the particle light has two layers a texel: what is seen
  directly, and what lies behind the glass the pixel shows. A step past the
  distance where the pixel's glass starts adds into the second. The glass
  pass writes, for every pixel it shades, where its glass starts along the
  ray, where its refraction sends the ray, how wide its frost blurs and what
  share it passes (`sdfGlassThroughPack`, two words a pixel of the glass
  image), and the composite reads the behind layer there, over the frost's
  disc, tinted by that share (`sdfCompositeParticlesBehind`). A streak behind
  a pane is refracted, frosted and tinted with what else shows through it.
- Particles add through a fixed-point buffer rather than a blended draw
  because a graphics pass can only replace its target (the pipeline compiler
  admits only `ShaderPipelineBlend.Opaque`), and the motes already added
  their light this way. The price is the buffer's grid: at two output pixels
  a texel a streak is at least two pixels wide and soft, and at one the
  buffer and its atomics are four times as many, which each tier chooses.
- An emitter that lands and whose cell follows the views draws the world's
  shelter: the cover entry of the shadow solution (`SdfMeshShadowCascades.CoverEntry`,
  `SdfWorldShadows`), a depth layer drawn along the emitter's velocity over a
  box as wide as its cell about each view's anchor, holding every caster the
  frame draws, glass included (the selection's glass-casts flag), kept by
  rectangles where a caster moves as a light's entries are. The views, glass
  and particle passes bind it with its camera (`meshShadowCover`,
  `meshShadowCoverCamera`, `meshShadowCoverTexels`) and read it through
  `frame/sdf-shadow-cascade.hlsli`, the cascade helpers every reader of a
  shadow layer shares: a falling particle in its shadow is not drawn, and the
  light and glass stages filter it into a shade program's `surface.sheltered`
  for a program that reads it. The upload copies a window of the layer about
  the frame's listener (`SdfKernel.ShadowWindow`, `SdfListenerShelter`) and
  reads back the share of its texels that hold a caster in front of the
  listener, which a speaker's feed follows (`listener.sheltered`). An anchored
  emitter takes no shelter. With no landing emitter no layer is drawn, a
  particle lands on nothing, and `surface.sheltered` and `listener.sheltered`
  read zero (open).

With no authored sky layers, the sky supplies zero radiance. Import
`worlds/standard/skies.puck` for a gradient backdrop or a more detailed sky.
A debug view's lit image bypasses the sky and atmosphere.

### The atmosphere

`render.atmosphere` is the air between the camera and what it sees, written into
the sky block's atmosphere lanes (`SdfAtmosphere`, packed by
`SdfSky.PackAtmosphere`). An absent section gives clear air with unit
transmittance. Each authored kind is off at zero density or extinction.

- The **fog**, `density` per world unit, alike at every height or, with a
  `height` profile, falling by a factor of e over each `falloff` above its
  `base`. It in-scatters the sky in the pixel's direction, or its own `color`,
  and, with a positive `anisotropy`, the light of every directional light by a
  Henyey-Greenstein phase of that anisotropy, so it glows about the sun (the
  same `sdfAirBodies` the haze uses, with the fog's own anisotropy). Zero, the
  default, in-scatters none of it. It ends at the sky, which is its colour at
  infinity.
- The **haze**, aerial perspective, takes its `amount` of the light along a
  level ray the far distance long and in-scatters the sky and the light of every
  directional light, which is what a light-casting body binds, by a
  Henyey-Greenstein phase of its `anisotropy`, so it glows toward a low sun. It
  lies before the sky as well as before the surfaces.
- The **medium**, water below a level `surface`, has its own `extinction` and
  in-scatter `color` and `luminance`, or a linear RGB `radiance` in nits.
  The fog and the haze fill the air above it, so a ray
  crossing the surface passes through the air and the water in order, and a
  camera below the surface sees the world and the sky through the water.

Each kind's optical depth along a ray has a closed form: a level kind's is its
density times the length, a height profile's is
`density · e^(−(y₀ − base)/falloff) · length · (1 − e^−x)/x` with
`x = dy · length / falloff`, which a ray parallel to the base (`x = 0`) takes as
its series, and the medium's is its extinction times the length below the
surface. The ray's transmittance is the exact product of its segments'. Within
the air the fog and the haze share the air's in-scatter by their optical depths.
`SdfAir` is the CPU reference for `shade/sdf-atmosphere.hlsli`, held by
`SdfAtmosphereLawTests`.

The bounded media a creation authors scatter the same bodies' light: a volume's
`scatter` is the share of each sample's extinction that scatters the sky block's
air lights toward the eye, by a mildly forward phase, beside the emission its
ramp gives it. The air lights are the first four lit directional lights, baked
with their radiance into the sky block, so the composite branches on no light
kind.

### The environment map

A residency keeps a 64 × 64 octahedral environment and nine second-order
spherical-harmonic coefficients per colour channel. The first map plane holds
the lighting-visible stack for fog and projection; the second omits panels for
reflections, where analytic angular rectangles preserve sharp highlights.
The planes share one evaluation of each lit layer per texel. Discs never enter
the environment. The published payload is 65,536 bytes of map and 144 of
coefficients, shared by every view and frame in flight, and a candidate pair of
the same size sits beside it (`SdfWorldTables.SkyEnvironment.cs`).

One `sdf.environment` graph instance per residency produces both buffers before
its lighting consumers, in four passes (`SdfSkyEnvironmentGraph`): `candidate`
renders a changed sky into the candidate map, `reduce` reduces it to its
coefficients, `publish` copies a candidate into the map the views read and
reduces it into their coefficients in one dispatch, and `screens` reduces the
acquired screen images. Only `publish` writes an exported buffer, so a candidate
that is skipped leaves every view standing, and no reader sees a half-written
map. It acquires the canonical observed view's panorama
images through the existing graph reads. Independent image feeds remain current;
world-derived images, including postprocessing chains, use their previous
publication to break feedback through the environment. The usual view reads
still demand those producers. Map and coefficients are separate named exports.
The source identity is the producer's owner and completed sequence acquired
with its image lease and fence. A changed publication or sampling map refreshes
a lit panorama even when its packed sky parameters are unchanged.
The candidate passes' signature moves with each candidate submitted and owed,
the publication's with each publication submitted and owed, so a recording the
frame's binding asks for again leaves the pass standing on the next frame. A
pass asked to record with no such work dispatches nothing: its buffer is the
tables', which holds its last write across frames and graphs.

The irradiance volume lights its probes' open rays from the same map, never
from a second render. The publication, which writes the map, copies its first
plane back to the host (`SdfSkyEnvironmentRecorder`), and the tables make each
completed copy a reading (`SdfSkyReading`): the map's mean radiance over each
probe ray's solid angle and its brightest texel, carrying the publication's
sequence and the label of the panorama images it read.
`SdfWorldTables.SkyReading` is the one door the volume reads it through. It
hands out only a copy of a publication the tables have not forgotten, whose
label the frame's settled latch allows, and reports a newer reading owed while
the copy held is not the latest submitted publication's, a publication is owed,
or a candidate's render or decision is outstanding. While one is owed the
volume reads `sky-reading-owed` among its settling terms, and a converging
frame waits for it before draining, so a converging view records a sky change
once its candidate is decided. A capture records the reading's label in the
volume's light, so a viewer losing a panorama's source withdraws the probes lit
by it, as it does for an opening.

No sky is rendered on the host (`SdfSkyEnvironmentRefresh`). A change of the
layers the lighting sees (`SdfSkyEnvironment.SameMap`) owes a candidate; the
device renders and reduces it, and the reduction's nine coefficients come back
to the host a frame or two later. The host compares them with the published
map's: the largest absolute irradiance difference over every normal and RGB
channel must reach one display code (1/255) of the published sky's brightness
before the candidate is published, and a smaller one is skipped. The maximum is
the extremum of each channel's quadratic on the unit sphere
(`SdfSkyEnvironment.IrradianceDifference`), in double precision on the host,
so the rule is the same on both backends and only the coefficients' float
rounding differs between them. Sub-code changes accumulate against the
published sky; camera-only changes and a still sky owe no candidate. At most
one candidate is in flight or awaiting its publication: a change while one is
decided waits for it, and a decided candidate is published before the next is
rendered, so the candidate map a publication copies is the one it decided on.
A sky that drifts with the same kinds of lit layers (a turning day, a sliding
deck) stands on its latest candidate for `SdfSkyEnvironmentRefresh.DriftFrames`
packs before its latest state is taken. A first render, a panorama (whose
acquired source is an exact refresh input), a kernel reload, or a submission
withdrawn, refused by its latch or left unproven publishes the candidate
rendered in the same frame without a decision; the candidate sky stands, since
it is derived from the packed sky alone. Each candidate carries a ticket, so
coefficients of a candidate forgotten meanwhile are never decided on, and a
copy that never arrives owes the candidate again.
With ambient and reflection both zero, no sky-coloured fog, no haze and no
physical transport consumer, no candidate is owed. An authored fog colour does
not read the map.

`world.counters sdf.residency.sky` counts the decisions, one a pack whose sky
the map lights by (`decisions`), the candidates the device rendered
(`candidates`), the sub-code ones among them (`skipped`), the publications
(`published`) and the drifts the standing candidate stood for (`held`). A
candidate dispatches the candidate map once and its reduction once; a
publication dispatches once. An active lit layer counts one evaluation per map
direction inside its mask and directional domain: stars and clouds exclude the
horizon and lower hemisphere, and the aurora excludes directions below its
lowest possible curtain. Every candidate writes 8,192 map texels and nine
coefficient texels, and every publication 8,192 and nine more.
The first map texel is integrated analytically as a constant and subtracted
before quadrature, so a constant sky has exactly zero higher bands.

The views pass convolves the coefficients by π, 2π/3 and π/4 for bands zero,
one and two, then applies the existing normal-ladder AO and the
`render.environment.ambient` gain. A constant radiance C gives irradiance πC.
The shared `sdfSkyPhysicalIrradiance` helper returns that irradiance before the
gain; physical diffuse transport divides it by π. `sdfSkyPhysicalRadiance`
filters the first, full map plane without the reflection gain. Both helpers
read the same environment and count their own lookup work once.
Reflections bilinearly sample the panel-free plane and apply the lighting
panels analytically in their authored order, under the
`render.environment.reflection` gain. Both gains default to one and zero
skips their work. Analytic panels use their layer frame, visibility, opacity,
mask and blend; roughness widens their angular rectangle and reduces its gain.
The map supplies the background beneath these reflection panels.

The composite filters the full plane for fog, including lighting panels.
Octahedral edge taps fold onto the adjoining texels. Queue barriers order all
views' reads before the next environment write; no view owns a second map.
The producer publishes its submission sequence with the actual reduction fence,
and completion is latched only when that fence signals. Displaying a view does
not establish environment completion.

### Surface transport

The atmosphere and the media depend on how far away a surface is, and a reduced or temporal
view's output pixel is a weighted blend of several render samples, each at its
own distance. A single distance per output pixel cannot describe that blend: at
an edge where a quarter of the pixel is a wall 100 units away and the rest is
sky, the sample under the pixel's center may be the sky's, and the wall's quarter
would then receive no atmosphere at all. Instead each render sample carries its own
transport, in the same premultiplied form as its color, so that blending samples
blends their transport by exactly the same weights.

For a sample with coverage `a`, color `C` and ray distance `t`, the atmosphere
lets through `T` of the surface's light and adds each kind `k`'s in-scatter
colour `Gₖ` by its weight `Wₖ`, where `T + Σ Wₖ = 1`. Its contribution to the
pixel is `a · (T · C + Σ Wₖ Gₖ)`, and the uncovered share `1 − a` shows the sky
`S`. Each `Gₖ` is a function of the pixel's direction alone, so for a weighted
blend of samples `i` with weights `wᵢ`:

```text
Σ wᵢ · [aᵢ (Tᵢ Cᵢ + Σ Wᵢₖ Gₖ) + (1 − aᵢ) S]
  = Σ wᵢ aᵢ Tᵢ Cᵢ  +  Σₖ Gₖ · Σ wᵢ aᵢ Wᵢₖ  +  (1 − Σ wᵢ aᵢ) · S
```

Each sum is linear in the samples, so each can be filtered like color. Views
writes the first, `aᵢ Tᵢ Cᵢ`, as the lit image's color; the alpha holds `aᵢ`.
The resolve computes each kind's **in-scatter weight** `aᵢ Wᵢₖ`, the fog's, the
haze's and the medium's, from each sample's own visibility record along the
sample's own ray, the ray its color's transmittance was taken along, once per
sample for an output group's tile of samples, and reads them beside the color at
every tap of the same
reconstruction footprint (`reconstruction.hlsli`'s footprint and running sum); the
temporal path sums them with the same Gaussian weights and reprojects them with
the same history weights. The composite then adds each `Gₖ` times its resolved
weight and the sky runs times one minus the resolved coverage, so a pixel's
atmosphere is its samples' atmosphere, exactly, whatever the footprint. The
colours are read once at the output pixel's own direction, the sky from the
environment map, as the sky's runs are read from their images. A kind carried
together with another would take the other's colour, which is why each is
carried apart.

A bounded medium does not blend the same way, because whether it lies in front of
a surface depends on that surface's distance. The composite therefore splits the
pixel into its surface share, of the resolved coverage, and its sky share, the
rest, and clips each share's media at its own end: the sky share at the far
distance, and the surface share at the harmonic mean of its samples' distances,
which the transport carries beside the weights, `aᵢ / tᵢ` (scaled to stay
precise as a half float). Where a footprint holds one surface, that mean is the
surface's own distance, so a medium behind an edge reaches only the sky share
and never paints over the surface. Where a footprint spans a step between two
surfaces, the harmonic mean lies toward the nearer one; a medium lying between
the two is the one case the clip does not reproduce sample by sample.

The transport is two words of four half floats an output pixel, and the history
surface keeps it among its per-pixel words (`SdfWorldPackage.HistorySurfaceWords`)
by holding the distance and the weight as half floats. A pixel the resolve copies whole from one render sample, which every
pixel is when the output has the render grid's extent and no jitter, as on the
first frame of a temporal epoch at native scale, carries that sample's ray
distance in the first word instead, marked by its top bit. The composite then derives the sample's transport at the
same line of code, with the same `precise` arithmetic, that a native view's
composite runs on the same sample, so that first frame equals the spatial frame
to the bit on any GPU rather than within the rounding of two half floats. `SdfSurfaceTransport` is the CPU reference, and
`SdfSurfaceTransportLawTests` hold the blend to the per-sample result. Because
each hit's transmittance is in the lit image, a change of an atmosphere density
reaches views and the resolve, while a change of a kind's colour, the fog's, the
medium's or the gradient the fog and the haze in-scatter, reaches only the
composite.

## Glass after the opaque image

The opaque chain draws one surface a pixel, so a surface that transmits what
lies behind it is a contract of its own, run once the opaque image exists. A
palette slot that declares `glass` (`SdfGlass`: the slot's `color` as its tint,
a `depth` over which light through it takes on that colour, an index of
refraction `ior`, and the slot's `roughness` as its frost) makes every shape in
it glass. Glass shapes bake into groups of their own
([the bake](#the-bake): `SdfMeshBakeGroup.Glass`, never merged with an opaque
instance), so a glass draw is glass whole. The opaque mesh pass and the
irradiance volume's trace leave it out: even shadowing glass neither blocks
nor bounces the probes' rays.

`glass.shadowDensity` authors shadow extinction per creation unit. Its engine
default is zero; a path of thickness `d` transmits `exp(-shadowDensity * d)`.
Placement scaling divides this coefficient as it does `scattering`.
The standard water package chooses its own density. Cascade selection routes
glass draws to the extinction pipeline once, while opaque draws retain their
entry and exit pipelines. Each existing cascade holds an optical-depth term
beside its opaque depths, with no separate glass shadow map or lighting pass.
The glass faces integrate signed density-weighted distances to that texel's
first opaque receiver, using the same integer optical-depth accumulator as
camera glass. Overlapping solids add extinction, air gaps cancel, and an
opaque receiver inside glass clips the path. The surface pass reads this term
where it reads cascade depths; the nearest glass entry sizes its penumbra.
This is a filtered cascade estimate: neighbouring texels describe their own
first opaque receivers, as the opaque depth filter does. It does not trace
glass for irradiance, reflections, or lights without cascades.

`glass.castsColor` lets the light a glass passes take on its colour. Its
engine default is zero, which casts no colour; at one the cascades add the
glass's own absorption (the tint over its `depth`) to the density in each
channel, so a pane colours the sunlit patch it casts as it colours what is seen
through it. Only a program with a drawn glass that casts colour gives its
cascades' optical buffers a colour plane, two more optical-depth sums a texel.
The surface pass's filter then answers each channel apart and writes the key
light's transmitted colour beside its visibility, and the light walk multiplies
that light's colour by it, for the default response and an authored light
phase alike. The standard's stained glass opts in; water and window panes
keep their grey shadow or none.

A view of a program with a glass shape runs the glass fragment
(`SdfWorldPackage.WithGlass`), between views and the sky, and
every later reader of the lit image reads the image the last of them writes
wherever the glass tiles show the pixel's tile:

| Pass | Does |
|---|---|
| `glass-clear` | Zeroes the glass pool's slots (`SdfWorldPackage.GlassSumWords` words a pixel, a tile's run a slot) of the tiles the previous raster listed, keeping each one's slot word as its previous one, and the glass tiles' counts and masks. |
| `glass` | Rasterizes the glass draws with no attachment. Integer sums hold the clipped path length, RGB optical depth, winding, and material key. The layer list holds the nearest `SdfWorldPackage.GlassLayers` front faces in distance order, the first the near interface, and a word holds the nearest back face. Every tile it writes sums in is marked in the glass tiles and claims a slot of the pool. |
| `glass-tiles` | Lists the marked tiles in tile order and the blocks of tiles that hold a slot, and writes `glass-shade`'s indirect arguments from the tiles' count and `glass-probes`' from the blocks'. Then resolves each listed pixel's nearest front face once into the sums' front words (its distance along the pixel's ray, cut at the opaque hit, and its shading and geometric normals), which `glass-probes`, the glass reflections and `glass-shade` read instead of resolving the face again. |
| `glass-probes` | Resolves lighting at the nearest glass interfaces through the shared spatial probe lookup (`sdf-probe-lookup-stage.hlsli`), a group for each listed block: compatible 4×4 representatives with neighbouring interpolation and extra slots at discontinuities, history of its own, and resolved cubes and traced-light visibility, its records and history in the glass pool. The gathers its history does not serve run after it in `sdf-glass-probe-gathers`, a job a lane. |
| `glass-shade` | Shades each listed tile into the glass image, writing every pixel of a tile where some pixel shows glass (the lit image's own texel where none covers it) and giving back the mark of a tile where none does; at a glass pixel, shading the layer list's faces, nearest first, each by the one loop body: the glass surface's normal and material are resolved from the face's draw and triangle as the surface pass resolves an opaque hit; the light behind is the lit image, read once where the ray, bent by Snell's law at each interface and carried through its share of the glass, carries on parallel to the pixel's ray to the opaque hit's depth, and absorbed by Beer–Lambert over the optical depth the sums hold; the interfaces compose front to back, each showing its own light under what the nearer ones pass; an emissive glass adds its emission (the material's `emissive`, scaled by its emissive lane) to what it shows; a material's flow layer (`sdfShadeFlow`, the one the light stage runs) tilts the normal it reflects and refracts by; the surroundings reflect by Fresnel as an opaque surface's do (`worldEnvironmentReflection` blurred by the roughness, then `sdfMeshReflection` from the pixel's one probe gather, the sky alone where no probe answers), and each light adds its highlight through the one light interface (`sdfLightResponse`), its shadowing the probes'; the medium and the contact (below) add their light; frost spreads the read over a disc of taps whose radius grows with each interface's roughness and its distance to what lies behind. |

For a closed solid each back face adds and each front face subtracts the
distance from the near plane to that crossing, clipped at the opaque hit.
The sum integrates exactly the intervals the ray spends in glass, to the
quantization of the integer endpoints. A separate signed sum weights the
same intervals by absorption per channel, `σ = −ln(tint) / depth`.
Absorption over a path of length `d` passes `exp(−σ · d)` of the
light behind. Paired faces cancel their common origin exactly in integer
arithmetic. A draw cut by a portal plane accumulates relative to the opaque
hit instead, since its crossings can be missing, and so does a draw whose box
lies wholly beyond the near plane, which no ray can start inside: its faces'
near-plane terms cancel along every ray, so measuring from the opaque hit gives
the same sum, its winding and material terms sum to zero and are left out, and
a face behind the opaque hit writes nothing, so glass hidden behind a wall
costs the raster no writes and the shading pass no tiles. Selection classifies
the placed box once per draw. Glass uses level zero, so its flat first-triangle
word can carry this choice to every fragment. In the glass detail row `crossings`,
texels count fragments and steps count crossings that reach accumulation.
In glass-shade, divide steps by texels in `layers` for layers
shaded per covered pixel, including starting media.

If the ray begins inside a closed solid, its back faces outnumber its front
faces. The winding and material key include faces hidden by the opaque hit,
so shading can apply the medium between the near plane and the first visible
surface even when the exit is hidden. A single homogeneous starting medium
adds scattered light sampled halfway along that segment. Overlapping starting
media contribute absorption. The starting segment composes in front of the
surface layers.

With several interfaces the
distance splits at the nearest back face: the near interface's share runs from
it to that back face (never past the next interface) and absorbs by its own
material; each later interface but the last takes an even part of the glass
left, never past the next interface, absorbing by its own material; and the
last takes the rest of the distance and of the optical depth (`sdfGlassShare`),
so a pane over a pool keeps the pane's tint thin and the pool's deep, and the
interfaces together absorb exactly what the sums hold. The even part assumes
the later panes alike, since the sums keep only the nearest exit. The glass pixel's coverage is the light behind's, darkened by
the luminance of the RGB share the interfaces pass. That share goes to the
composite in the glass's sky filter (one word a render pixel of each tile that
shows glass, in the glass tiles), and the composite tints its sky share by the
filter's chroma, so the sky behind a stained pane shows through tinted as the
opaque light behind it is, at the pixel's own direction, unrefracted and
unfrosted. The composite binds the tiles only in a frame whose glass passes ran;
otherwise it reads the tables' dummy, which shows no tile, and passes the sky as
it is. A frosted read leaves out each tap
that lands on a surface nearer than the glass, as the centre read does, so a
frame, came or arch in front of a pane is not spread over it. The reflection and the
highlights pass through the atmosphere over the glass's own distance; the light
behind carries the atmosphere over the opaque hit's distance already, and the
composite's in-scatter and media composite at the opaque hit's distance.

A glass can also be a **medium** (`scatter`, `scattering`): over a distance
`d` through it, a share `1 − exp(−scattering · d)` of what it shows is the
light arriving at its surface as a surface of the scatter colour would show it,
and the light behind fills the rest, so a deep pool turns its scatter colour
while its shallow margin shows the steps. The arriving light is what a white
surface there would receive: the lights through the one light interface, the
sky's ambient and the volume's indirect light from the same gather the
reflection reads, under the local adaptation. A **contact**
(`contact { reach, coverage }`) adds coverage to the slot's flow where the
opaque hit lies within `reach` of the glass surface along the ray, so foam
gathers at a step, a pier or a bank in the flow's own pattern; the flow's
revealed coverage covers the glass with its surface, lit by the same light. The
glass reads the lit image once (or the frost's disc): the medium, the contact
and the revealed surface are functions of the thickness, the distance to the
opaque hit and the arriving light alone. Each interface scatters, touches,
emits and flows by its own material over its own share, so the reservoir seen
through the pavilion's pane shows its surface, waterline, medium and flow under
the pane's tint; the light of the interfaces behind one, transmission included,
is what it transmits. A slot with neither is the clear absorbing glass above.

**The layer list.** The interfaces a pixel shades come from the sums' layer list
(`frame/sdf-glass.hlsli`), and its first entry is the nearest front face, so the
glass raster draws with no attachment (`frame/sdf-glass-front.hlsli`). Every
visible front face enters it as one 64-bit key, its distance's code above its
draw and triangle, stored inverted so the cleared zero is empty: at each of the
list's `SdfWorldPackage.GlassLayers` entries a 64-bit atomic maximum keeps the
nearer key and hands the one it displaced on to the next entry. Whatever order the
faces rasterize in, the list ends holding the nearest that many in distance
order, ties going to the lower draw and triangle, so a pixel's words are
identical for every raster order (`SdfGlassSumsDeviceLawTests`). The probe lookup
and the shading pass take the first entry as the near interface and walk the rest
after it (`sdfGlassNextLayer`), placing each face at its triangle's plane. A face
past the list's length absorbs through the sums but is not shaded. The key holds
a 22-bit distance code, which orders faces about four millionths of their
distance apart (0.04 mm at 10 m, 0.4 mm at 100 m), a 22-bit draw and a 20-bit
triangle: a face of a draw past the mesh region's first four million, or of a
triangle past its mesh's first million, absorbs but is not shaded either. The
key's atomics need 64-bit buffer atomics, which every device Puck creates has:
Vulkan's `shaderInt64` and `shaderBufferInt64Atomics`, and Direct3D 12's shader
model 6.6.

**The glass pool.** The sums, the glass image and the glass lookup's records and
history hold a slot for each tile of the render grid the view's glass can cover,
not for every tile (`ShaderPipelineCountBasis.GlassTiles`). The raster claims a
tile's slot as it first writes in the tile, without waiting on another lane, and
the tile's slot word in the glass tiles names it for every later pass; the glass
lookup runs a group for each block of four by four tiles that holds a slotted
one. The host bounds the tiles the frame's glass draws can cover from their boxes
as it prepares the frame, fits the pool to twice the bound, grows it as the bound
rises and gives slots back about a second after the glass has left
(`SdfGlassPool`). Nothing waits for the pool: a frame whose glass outgrows the
installed pool before a grown one lands shows no glass only in the tiles its
claims were refused, for a frame or two. `world.counters gpu pass
sdf.world$glass-tiles` counts the pool's slots, those the frame claimed and the
tiles it found no slot for.

**The cost of a layer.** Nothing runs for glass while no glass draw's box meets
a view's frustum (`SdfWorldPasses.GlassSeen` skips every glass pass). Each
glass fragment pays its sums' atomics as before and, if it is a visible front
face, at most `GlassLayers` 64-bit atomic maximums, fewer once the list is
full of nearer faces. Each interface the shading pass shades pays one surface
resolve, one probe gather (the nearest reuses the glass probe history), one
light walk and its program's phases, so a pixel costs about one glass interface
a layer it actually shows; a pane alone costs what it did. The list adds
`GlassLayers × 8` bytes a render pixel to the sums.

The [temporal resolve](#temporal-reconstruction) keeps opaque colour and its
receiver together in history. Screen-space reflections read that same opaque
history. Where the current output footprint includes glass, the resolve takes
the glass image at the current jittered sample positions and filters the
footprint for the composite. Each footprint can contain transmission,
reflection and several interfaces with different motion, so the opaque
history cannot reproject it. A footprint that stands still keeps the glass
window instead (`SdfWorldPackage.GlassWindowWritten`): the filtered glass
image's eight phases, its colour in a shared-exponent word and its alpha as a
half float, whose mean it shows once every phase is held. That is the same
stationary window the opaque image keeps, under the same stillness and
phase-change tests. The window is pooled by output tile, with as many slots
as the glass pool. A pixel is windowed while its footprint meets glass at
any jitter offset (`sdfResolveGlassNear`, the 3×3 samples about it), not
only this frame's, so a silhouette's pixel keeps every phase and shows their
mean whichever side the jitter samples. A tile claims a free or lapsed slot
while any of its pixels is near glass. A tile the pool has no slot for shows
the current glass, as a moving footprint does. A still windowed pixel
composites with the air its opaque window holds, not the spatial filter's
nearest tap, which flips across a depth edge with the jitter. Captures, the capture gate
and its taint rules see glass as any surface: the glass passes read nothing
external. A debug view's image passes through the glass pass unshaded, and the
pick reads the visibility record, the opaque hit behind the glass.

The limits: the nearest `SdfWorldPackage.GlassLayers` interfaces at most
reflect, refract, emit and scatter. A farther front face's glass absorbs within
the last interface's share, and what lies beyond the last shaded interface is
the opaque image, never shaded as glass; the later interfaces' shares assume
panes alike; coloured light reaches a surface only from the key light's
cascades (`glass.castsColor`), so a second light and the irradiance volume's
bounce stay uncoloured; the sky seen through glass is not refracted and is darkened rather than
tinted; refraction reads a screen-space neighbour, so what lies off screen or
behind a nearer surface reads the pixel's own sample; exit refraction and reflection for a submerged camera are open; the glass
surface reads no screen-space occlusion and no cascade, its shadowing coming
from the probes alone; and glass in the irradiance volume is an open item ([lighting and GI](../../../plans/open-items.md#lighting-and-gi)).
A world with no glass shape allocates and runs none of this; `world.budget`
prints the glass storages' bytes and the glass draw count, and
`world.counters gpu` the glass passes' work.

## Temporal reconstruction

A view whose quality asks for it (`SdfViewQuality.Temporal`) reconstructs over
time: it renders a jittered sample each frame and resolves the samples it has
gathered into its output. It runs `SdfWorldPackage.TemporalFragment`, the
reduced fragment's passes at its render ceiling, native or reduced, so a native
view gains a `resolve` pass too. In `Puck.World`, `world.temporal` turns it on
for the world's own views; the quality presets carry it, off at `low` and on at
`medium` and `high`. The world's own views are every view the presentation lays
out at `WorldFramePresenter.ViewQuality()`: seat views, the operator pose, and
layout slots that name a camera alike, so a named-camera slot reconstructs and
its settled still converges over the held renders. A camera view a screen films
never reconstructs (its quality restriction,
`WorldRenderSettings.NestedRestriction`, does not ask), and neither does a session
view. Beyond that a nested view gives up only what the world's `render.nested`
table says at its presented share of the display.

A device or quality table's `viewsRate` lets a temporal view that shades in
bins hold the 8×8 render tiles whose shading inputs did not change. The
standard's `high` tier sets these values in `worlds/standard/quality.puck`.

| Field | Default | High | Meaning |
|---|---:|---:|---|
| `interval` | 1 | 4 | Frames from one shading of a held tile to the next. At 1 every tile shades on every frame; 4 is the one other value. |
| `lightChange` | 0 | 0.125 | Relative change of a pixel's light, or absolute change of its coverage, between two samples of one jitter phase, past which its window restarts. |
| `detail` | 0 | 0.125 | While the view moves: the most contrast the samples about a pixel may show (the range of their brightness over its sum, 0 to 1) and the pixel still be carried. At 0 a moving view carries nothing. |
| `lobe` | 0 | 0.25 | While the view moves: the most of a material's narrowest specular lobe the eye may cross over the interval, as the angle of the eye's travel at the surface over the lobe's roughness. At 0 a moving view carries nothing. |

At `interval` 4 the surface pass surveys each tile as it writes the tile's
records and decides whether it holds (`sdfViewsRateSurvey`,
`sdfViewsRateHolds`): the frame before granted it a licence, because neither
it nor a tile beside it named a cause, it names none now, and it is not its
turn. No pass lights or shades a held tile: its pixels take no occlusion or
shadow job, the probe lookup writes them no mix, the reflection pass neither
traces nor answers in it unless a tile beside it shades, it is in no bin, so
the filter and views do not visit it, and the resolve shows its pixels'
history. The one exception is its margin: the pixels within the filter
window's reach of a tile that shades take their occlusion and shadow jobs, so
that tile's filter reads what it reads when every tile shades. On its turn,
one frame in four, a tile shades whole through the same bins and kernels as
any tile, so each phase of its window holds the sample that shading every
frame gathers, and the converged picture is the one `interval` 1 shows. A view
without bins shades every tile. `world.views-rate 1` and `world.views-rate 4`
switch the interval and keep the bounds, and `world.views-rate 4 <detail>
<lobe>` sets the two a moving view holds within.

While the view moves, a held pixel is carried: the resolve shows its
reprojected history where its own receiver test accepts it, keeps the
history's weight and mark, and leaves the pixel's air to the sky pass, which
derives it from the pixel's distance. The survey lets a tile hold only where
every pixel's history is settled, shows the same receiver, and lies within
`detail` and `lobe`; any other pixel names `rate-view` or `rate-new`. A pixel
settles under a moving view once its history is at full weight and the
samples about it agree with it within `lightChange`, and its receiver word
then holds the detail the resolve measured about it. In `sdf.world$resolve`,
`rate-carried` counts the carried pixels in steps and, in texels, the held
pixels whose history did not stand, which show the samples about them for
that frame.

A cause is an input of some pixel's shading that changed since its history was
written. The survey reads most of them from the settle mark the preceding
resolve left in the pixel's history (the top two bits of its receiver word):

| Row | The tile shades on every frame while |
|---|---|
| `rate-gathering` | a pixel's window is not whole: for a jitter period after its surface arrived, or after its light changed past `lightChange` |
| `rate-new` | a pixel's history shows a draw that has since moved, left or changed its look, or, under a view that moved, another receiver or none |
| `rate-glass` | glass shows within 24 render pixels: its shading reads the lit image about it |
| `rate-changing` | a pixel shows a screen or a rippling opening |
| `rate-timed` | a pixel's shading program reads the clock or a world lane, and that input moved since the preceding frame |
| `rate-moved` | a pixel's draw moved since the preceding frame |
| `rate-view` | the view moved since the preceding frame, and a pixel's history is not settled or lies past `detail` or `lobe` |

A tile beside one that named a cause in the preceding frame has no licence and
shades too (`rate-neighbour`), as does one within glass's reach, so every
pixel of a tile with a cause gathers its whole 3×3 of samples from its second
frame on. In its first, the held tiles beside it lit no margin for it: its
filter takes their pixels as missing and its pixels keep no phase of their
windows (`SdfShadeTileStarved`). A change the survey
has no input for is a change of light: a shadow that moves, a lamp, a screen's
glow on the room, and the picture beyond an opening that does not ripple (a
portal or a mirror keeps a window like any surface). One that starts inside
held tiles is met on each tile's turn: the pixels that find it restart their
windows, their tiles and the tiles beside them shade from the next frame, and
from there the change is followed while it crosses no more than a tile a
frame. A change smaller than `lightChange` restarts nothing and reaches a held
tile's window over four jitter periods where a tile shading every frame takes
one.

The tiles lie in blocks of eight by eight, whole groups of the surface pass
and the probe lookup, and a frame shades one of the four classes of block
(`sdfViewsRateTurn`). A pixel any of whose 3×3 samples lies in a held tile
stores no phase that frame (`sdfResolveHeld`), so a phase is always gathered
from samples shaded together. The class steps back once each jitter period,
which brings every class to every phase in four periods, and the blocks shift
by half a block every four periods, so within sixteen every pixel has
stood inside a block through every phase. Cadence keeps a view rendering for
those sixteen periods after its last change before it lets the view stand.

The four classes replace a phase on different frames, so light that flickers
by less than `lightChange` reaches neighbouring blocks from different moments,
and a wall lit by it can show the blocks faintly, by a few hundredths of its
brightness at the standard's bound. `lightChange` is the bound on that: lower
it and those tiles restart and shade on every frame (`rate-gathering`); at
zero a tile holds only while its samples repeat exactly.

Read the benchmark's `work` rows or use `world.counters gpu pass` with
the pass name.

- In `sdf.world$surface`, `rate-survey` counts surveyed tiles in steps
  and pixels that read history in texels. Its other two counts split
  `rate-new` by pixel: `gpu.sky.evaluations` holds the settled pixels whose
  stored receiver did not stand, and `gpu.sky.hashes` those whose stored
  generation is not their draw's.
- In `sdf.world$views-bins`, `no-program` and `program` count the tiles each
  bin shades this frame, with their pixels in texels. Every surveyed tile then
  counts once: in `rate-held`, in `rate-turn`, in `rate-neighbour`, or in the
  row of the highest cause it carries, in the table's order. Those rows sum to
  the view's tiles, and all but `rate-held` to the two bins' rows.

The filter pass's own steps count light directory entries read, including
globals and repeated entries rejected by the first-cell test. A range
shared between depth clusters counts once. `cluster-lights` counts pool
words written in steps and lit clusters in texels. Check `lights-dropped`
and `tiles-unpooled` before comparing lists.

In the probe lookup, `lights-rounded` counts traced lights beyond a
slot's capacity (`SdfViewsProbeListedLights`). An absent light takes the
slot's whole measured weight. `groups-without-extras` counts groups whose
extra gathers did not fit in the pool and its texels count the requested
gathers. Those pixels use their cells' representatives.

Each view's history is its own fragment's: two versions at the output extent,
two allocations each, the one the next frame reads through
`ResourceReference.PreviousFrame` and the one it writes. A resize carries a history buffer only when
its resolved byte capacity and element size still match. A history version advances only when its
writer records and its submission succeeds: a failed or skipped write keeps the
last successful history and the sample count that went with it, reading history
demands nothing of its writer, and device loss starts from none.

- The **history color** holds, per output pixel, what the pixel shows: the lit
  color in its RGB and the coverage in its alpha, premultiplied as the lit image
  is. The composite reads it as the view's lit image, so a temporal view holds no
  second image of the output extent.
- The **history surface** holds the words that follow a pixel's motion
  (`SdfWorldPackage.HistorySurfaceWords`, laid out by
  `frame/sdf-history-surface.hlsli` and read only through it): the visibility
  identity of the pixel's receiver, the render sample nearest its center; a
  receiver word with that sample's distance along the output ray, the samples'
  summed weight, capped at one jitter period of full-weight samples, and the
  generation of the receiver's draw; and the stationary window's phases word,
  a nibble a jitter phase naming whether the window holds it and its coverage
  in `SdfWorldPackage.HistoryCoverageSteps` steps. The words lie in planes, one
  word of every pixel per plane (`sdfHistoryWord`), so a wave reads or writes one
  word of adjacent pixels in one transaction.
- The **stationary window** (`SdfWorldPackage.HistoryWindowWritten`,
  `SdfWorldPackage.HistoryWindowWords` words a pixel in the same planes) holds
  each jitter phase's color over its coverage, a shared-exponent word, and one
  sample's air at the sample's own precision, which every phase composites with,
  so a still depth edge whose samples the jitter moves from side to side adds the
  same in-scatter every frame (the nearest surface the window's phases saw, or
  its group's turn's phase on that surface). It is not history:
  it is one retained buffer the resolve updates in place, zeroed once. A pixel
  reads and writes only its own window words, and keeps its window only while
  its history comes from its own position, so no invocation reads what another
  writes in the same dispatch; a pixel whose history comes from anywhere else
  restarts its window at this frame's phase. Each frame writes only the current
  phase's word, rather than copying the whole window into a second copy. A
  complete stationary window shows its own mean and reads no reprojected
  history. A group takes a turn each period to sum all eight phases for
  pixels with a fresh sample. Other fresh samples update the stored mean by
  an eighth of the difference between the new and old phase terms. A copied
  centre leaves the phase and mean untouched under reuse.

The views pass also writes a one-channel **reactivity** buffer at the render
extent, which only the resolve reads: one where a display screen's picture covers the
pixel (its edge band—the face's outermost pixel and a screen material's soft,
rounded edge, with a pixel's footprint inside them—and an opening, a portal's
window, are zero and keep their history like any surface, so the face's jittered
edge resolves like any edge; `sampleScreenSurface` measures that band once, for a
display with or without a material),
zero for every other surface. Emission is not reactive: an emission that changes
is a shading change the clip below shows at once, and a steady one, a power light
smaller than a pixel, needs the history the resolve gathers over the jitter.
Under a temporal view a screen reads its image along the pixel's unjittered ray,
so the image holds still while the jitter moves.
Coverage stays in the color's
alpha. The sky, the atmosphere's glow and the bounded media never enter the
history: they composite after the resolve. The atmosphere's transmittance does,
inside the lit color, as a property of each sample's surface.
In a view that resolves, views also stores each sample's **air**
(`SdfWorldPackage.SampleAir`): the atmosphere's in-scatter weights and the
scaled inverse ray distance along the sample's own ray, from the one evaluation
it makes for the transmittance. The resolve's transport for an output pixel is
its shown coverage times the air of the nearest surface its footprint sees, the
nearest-depth sample's, so it evaluates no atmosphere, and the air of a still
depth edge is one surface's whichever side the jitter samples; only a pixel it
copies whole from its one sample hands the composite that sample's distance to
evaluate its own.

Whether a draw stands where the preceding frame placed it is answered once an
upload, not once a pixel. After the region copies and the previous tables'
copies and seeds, the still pass (`passes/sdf-mesh-still.comp.hlsl`, recorded
by `SdfWorldTables.RecordStill`) writes four bits a draw, eight draws a word
(`SdfMeshStill`). The placed bit means no skin or displacement moves the draw,
its pose words equal the previous table's and, for a draw riding its frame
slot, the slot's row equals the previous table's; the thinned and bent bits
follow the draw's flags. Every reader of a draw's motion (the surface pass's
motion writer, the resolve's previous point and still-footprint walk, the
receiver-still test and the rate survey's anchor) reads that word through
`sdfMeshDrawUnmoved` and tests only what depends on the view: a thinned draw's
size while the viewer moved, a pose overlay's slot, and a bent draw's lean.
The words stand while an upload changes nothing they compare
(`SdfWorldTables.StillOwed`). A set placed bit is true because the upload is
the one door every pose write and every previous-table copy passes, and the
still pass runs after both; where the bits are coarser than a reader's test, the
reader loses a still frame, never shows a stale image.

The temporal resolve takes, for each output pixel, the 3x3 render samples
nearest its center, each weighted by a Gaussian of its distance in output
pixels. It reprojects the pixel through the nearest-depth sample's motion
(`frame/sdf-reprojection.hlsli`, the one reprojection implementation, through its
draw's previous pose and the instance's previous view), or, where
the 3x3 saw no surface, through the camera's rotation alone. History at the moved
position is rejected when the history surface there names another identity or a
ray distance more than 5% from the reprojected one; the pixel then shows the
spatial path at this frame's sample grid and its history restarts. Surviving
history is clamped component by component to the 3x3's YCoCg box, so correcting
chroma leaves an already valid luminance alone, including when a chroma interval
has zero width. The box is the 3x3's extremes narrowed to its mean within a few
of its standard deviations (`SdfResolveVarianceDeviations` in
`sdfResolveVarianceBox`, Salvi's variance clipping):
the extremes alone reach as far as the brightest sample, so one bright reflected
or emissive sample among dark ones would let a stale reflection survive across
the whole neighbourhood. The receiver carries its history by its own motion,
which a reflection on it does not share; the reflection's own history is read by
the reflection pass at the mirrored hit's motion, and the variance box is what
keeps the receiver's stale copy of it out. It is weighted down by the reactivity and joined by this frame's
samples. The reactivity the resolve reads is the pixel's own sample's, the tap
nearest its center, so a steady pixel beside a screen keeps its history. A
reactive pixel shows the spatial path by its reactivity, on the
unjittered grid, whatever weight it gathered: this frame's samples alone gather a
weight that swings about one sample's as the jitter moves, and blending by it
would switch a whole screen between the two filters frame by frame.
Non-finite history colors are rejected before clipping. History writes stay
within the half-float range; a picture that is not finite shows nothing and
stores zero weight, so a bright transient cannot contaminate later history after
its source recovers.

The resolve reads the render grid once for each group of 8×8 output pixels, into
group memory: every sample's colour over the rectangle any of its footprints reads
(the spatial path's 4×4 included), and each sample's
surface (identity, ray distance, tangent plane and reactivity) only over the core
its 3×3 footprints read (`sdfResolveTileCore`). The bins pass's decision and the
glass tiles are read once for each render tile the group touches. A pixel then reads its
taps twice from group memory, their surfaces before it reaches its history and
their colours after, so no step holds what another needs: the kernel's register
count, which bounds how many groups a compute unit holds, is its largest step's,
not their sum. A moving pixel's history is read as Catmull-Rom through nine
bilinear taps (`puckCatmullRomBilinear`).

A stationary, nonreactive receiver also keeps one sample for each jitter phase:
the phase's color over its coverage in a word of the window and its coverage in
its nibble of the phases word. Once all eight phases are present, the pixel shows
the window's mean, each phase weighing an eighth: its coverage the phases'
coverage codes summed, which is exact, so a covered pixel stays exactly covered,
and its color the mean of each phase's coverage times its color, so the two
agree. The current phase replaces its own word and nibble; the other phases
survive the current neighborhood's misses, so a sub-pixel detail (a device's
power light, a label's stroke, a thin trim) that only some phases hit keeps the
share a supersampled image gives it. Repeating the same phase inputs gives the
same bits on every frame, without the newest-phase bias of an exponential mean
capped at eight samples. A tile that shades on every frame replaces every phase
within one period, and a held tile within four.
A rejected receiver, reactivity or motion past 0.05 output pixels
restarts this window; the clipped resolve supplies the image while it fills, and
a detail the jitter hits only in some phases pulses during those eight frames.
`SdfWorldPackage.TemporalPeriod` owns the phase count and history capacity.

History epochs are free: a reset sets the instance's frame count to zero, and the
resolve then reads no history, so the first frame after a cut, a follow or a
portal crossing, a view or extent change, a parked view shown again, a debug view turned on or off, or
reconstruction turned on is the spatial path's frame exactly, at the sequence's
first sample, the pixel center. Under `world.cadence on`, a still temporal view
usually renders one jitter period after its inputs last change and then
stands (`SdfTemporalHistory.Stands`). A mature view carrying unshaded
history allows four periods after a change. After a history restart it
needs a period and one render (`SdfWorldPackage.ConvergedRenders`), since the epoch's first
render reads no preceding frame and so reflects nothing on screen. A render-grid dip or recovery
restarts this settling period, including a grid change that takes effect only
when a replacement graph installs. A view the display stopped showing is parked:
the render graph counts the frames its schedule leaves an instance unread, which
means nothing the display shows reaches it, held consumer outputs included.
Cadence gaps in a consumer do not park its nested views. Every recording carries the count
(`RenderGraphPackageRecording.UnreadFrames`), and `IsUnchanged` receives it too.
The count is part of the epoch, so a temporal view shown again starts
a new epoch while a spatial view's still output stands without a render.

A plain capture (`converge: 0`) observes the next normal temporal sample and
keeps clean color history. An explicit converging capture starts its
sample sequence at zero. On every frame a capture waits, any capture also
discards retained state that read unfilled external content before recording
filled inputs: a tainted temporal history restarts, and a tainted sky
environment or screen emission is projected again from the capture gate's
fills, so taint that returns after a reload or a lights change never holds the
capture. A presented capture, which holds no frame, also skips the period of
renders a restarted history takes to converge, so its frames show the steady
image the display settles back to.

This shows in the World's GPU counters (`world.counters gpu` in the debug
world). A camera pan starts another convergence period, during which the World
submits new shading and resolve work. After settling, a view's completed
submission stays unchanged across further frames while the root's submission
advances. The counters retain the last completed sample's counts; an unchanged
submission means no additional work, rather than a new sample reporting zero.
Panning again produces another submission.

A temporal view that follows a portal crossing into another world keeps
reconstructing there. The other world's residency builds its resolve pipeline
only on request, so when a followed view changes residency `SdfWorldPasses`
requests that residency's resolve pipeline from the build source the departed
one used; until it is ready the view holds the departed world's image, as any
follow it cannot yet make does.

The view's display pass sharpens what a temporal view resolves: a
contrast-adaptive sharpen of `world.upscale-sharpness`'s strength over its exposed
scene light at the output's own extent, before the scatter, the tone curve and the
encode; at sharpness 0 the light passes unsharpened. Flat colours pass through
unchanged and saturated edges sharpen. `place` then copies the working image
exactly where its rect has the image's extent.

## The bake

`SdfMeshPathBake`, one per residency, bakes the residency's program into meshes
while a bake is pending, sampling through the residency's background GPU work
(`SdfGpuWork`, its bake client `SdfMeshBakeGpuWork`) rather than any pass of a
view. A group is
the instances one rigid frame moves: every active instance riding one
dynamic-transform slot, or one static copy, the run of a placement copy's shape
instances of one bake union (`SdfInstanceRange.BakeUnion`, which
`SdfProgramBuilder.BeginBakeUnion` numbers; the static stamper opens one for a
copy's shapes in their authored order, each warped shape standing apart, and the
field graph moves a warped shape past the later members only where that order
cannot be observed, so it splits the union otherwise); the segments
no instance owns form one more group. A job of the background work is one batch
(`SdfMeshPathBake.TryTake`): `sdf-mesh-bake-mask` writes each lattice's group
selection into its instance mask words (a run selected as `-(first + 1)`, its
length in the high half of the lattice's mode word), and `sdf-mesh-bake`
samples up to 240 lattices through the interpreter, one call site, with only
the group's instances in the walk (`sdfMapOmitWorldSegments` drops the unowned
segments from it). The work keeps a ring of slots, each submitted on its own
fence and refilled once its job completed and its samples were copied off, and
takes the background budget's live share of the GPU's time
(`SdfGpuWorkBudget.Share`, at most `SdfGpuWork.GpuShare`) by each job's own
timestamps, so a cold bake samples as fast as its groups ask for lattices
rather than one batch a rendered frame. In play, a batch fits the live
allowance at the bake's measured rate. A held frame has no time allowance
because it queues no frame behind the work. The work is stepped at the frame's
pumps and inside the host's wait between frames (`HostWaits.Pace`), which a
job's fence, a readied lattice and the budget's next credit end early, so a
slow present does not pace it either. Sampling windows retain the original
lattice's positions and output order, so contouring receives the complete
lattice whatever the frame allowance. A take
takes its lattices in the groups' order, not round robin, so the groups finish in
order and each lands in the shared mesh library (`SdfMeshLibrary`) as it finishes: a
body that crosses into another world mid-bake leaves the groups it finished there,
and the world it reaches, or returns to, takes them rather than baking them again. On
the debug world, a crossing into the garden five seconds into the bake and straight
back leaves 36 of the body's 177 groups to bake again on return, where round robin,
which finished none before the end, rebaked all 177. A
group refines from a coarse lattice over its bounding sphere to the box its
surface can cross, then samples a final lattice of at most 65 samples a side, no
finer than 1.5 cm, in slabs of whole planes, values alone. A static copy of
several shapes bakes as their union, so plates that share a face (the test
room's walls on its floor and under its ceiling) make one surface with a crease
where they meet rather than two meshes fighting over the face. Its final lattice
keeps each shape at the resolution its own lattice would give it: a cubic lattice
past the per-axis cap at the finest shape's spacing, coarsened until it holds at
most about a million samples (never coarser than the capped lattice over the
union's box), and every shape whose own spacing (its bounding sphere's box at 65
a side, no finer than 1.5 cm) stays finer than that by half again is a region the
refinement measures at that spacing whatever its samples show
(`SdfMeshPathBake.UnionFinal`, `SdfSampledLattice.Refine`'s regions). A folded
shape's copies are members of the union one by one, each with its own box, so a
fold bakes as its copies stamped apart would (`WorldShapeDetail.StaticFoldParts`;
past about a thousand copies a repeat's neighbouring cells share a member). The
coarse search keeps every member's box whole, since a copy thin in two axes, a
rope strand or a rail, can pass between its samples unseen
(`SdfMeshPathBake.Refine`). On the
debug world the room bakes at 5.5 cm with its smaller block refined to 2.7 cm,
and the groups drop from 193 to 187. The samples are read
back and contoured on the thread pool by `SdfSampledLattice`, manifold dual
contouring (`SdfDualContouring`) over a lattice whose spacing may differ per
axis. A crossed cell holds one vertex for each patch of the surface inside it:
its patches are the connected pieces of the marching-cubes surface, found from
the eight corner signs alone by joining the sign-changing cube edges along each
face's marching-squares segments, so a cell two sheets cross holds a vertex for
each and no edge of the mesh is shared by more than two quads. A face whose
diagonal corners agree is cut to separate its inside corners whichever cell
reads it, so the two cells that share a face agree and the mesh has no crack. The
walk a group samples through answers that group's instances alone, compiled
parts and rigid plans included. The bake reads each group's shape and scope
clamps directly. `SdfFieldDeviceLawTests.Instances` compares those samples to
the CPU evaluator over an instance alone on Vulkan and Direct3D 12. A shape
under a non-uniform `Scale` still samples a lower bound of its distance.

Static shapes also declare feature spacing through `SdfInstanceRange.Detail`:
an eighth of the smaller sweep radius, a quarter of shell thickness or rounded
profile radius, a thirty-second of the smallest half-extent for a warped shape, a thirty-second of
the wavelength for cellular relief, or the crest's bend of a sine relief or warp
(`ShapeWarpDocument.ReliefRadius`) at `SdfSampledLattice.RoundCell`. `WorldPlacementStamper` takes the tightest
of these at placement scale; a scoped creation takes its tightest shape's
spacing. These regions refine surface cells even when their corner signs need
no topological repair, up to eight subdivisions per coarse axis. This gives thin
strands smooth surfaces and warped corners enough samples to meet cleanly. A cell
only a region refines, at an even split of four or more and held by no glyph
region, is measured in two rounds (`SdfSampledLattice.RefineNear`). The first
measures the corners of its sub-cells, each two of its fine cells a side. The
second measures the sub-cells the surface can enter, judged from the first
round's values and their second differences, and, in a cell a gap region holds
(an air gap narrower than a cell between two flat faces), every sub-cell the
gap's support meets. Every other sub-cell interpolates its corners.
[A region cell in two rounds](#a-region-cell-in-two-rounds) holds the test and
the invariants it keeps.

A 1.5 cm cell cannot hold what the Moth's armour is made of: shells that thin to
a knife edge (the top of a shin, the helmet's rim), paint layers a millimetre
proud of the plate beneath, and shells resting on the joints under them. Its
samples step over a sheet thinner than a cell, so the mesh frays into fragments
with the joint showing through, and a material boundary inside a cell lands
wherever the cell's corners put it. So the final lattice refines where its
samples cannot resolve the surface (`SdfSampledLattice.Refine`):

- a cell next to a lattice edge that a sheet or gap thinner than a cell crosses:
  a run of one sample between two of the other sign whose crossings lie less
  than a cell apart, or two samples of one sign whose values fall steeply toward
  each other from both sides and meet below the surface, a sheet that passed
  between them. "Steeply" is measured against the field's own change over a
  step there, since a scoped, flared or non-uniformly scaled shape's field reads
  well under the distance (a fifth of it on the Moth's shins), and a test in
  world units misses every sheet such a field holds. A solid's edge or corner
  that a line crosses near its tip, or grazes, is as thin along the line, but
  the lines beside it either cross its body two samples thick or more, which a
  sheet thinner than a cell cannot, or see it along one direction alone, where
  a sheet spans both directions across the line that caught it
  (`ThinBeside`: a line beside it on each cross axis must cross the same sheet
  or gap thinly within the window): such a cell does not refine, and the
  contour's tangent planes keep the edge sharp at the lattice's own spacing. An
  acute rim (a cone's foot), a cut tilted against the lattice or a box turned
  off every axis would otherwise refine in patches along its edges and at its
  corners, and the merged cells around each patch cut the crease at the coarse
  spacing or fold its fine vertices into slivers along it;
- a crossed cell whose corner signs hold more than one surface patch, two sheets
  in one cell.

A cell whose outside corners report different materials is not refined for
that: the material cut searches each boundary along the mesh's own edges, and
a seam between two materials refined along a concave crease merges its fine
cells into collinear vertices whose quads fold.

Each such cell is measured again as a points lattice at a fine spacing: the cell
split into as many parts as bring it to 5 mm (`FineCell`), at most four along
each axis. Every cell touching one is contoured at the fine spacing too, from
its coarse corners' interpolation, and merges each connected piece of its fine
surface into one vertex, so it adds no triangles and the mesh has no crack where
the resolution changes (`SdfDualContouring.ExtractRefined`). A sheet thinner
than the fine cell is closed before it contours (`SdfSampledLattice.CloseSheets`),
in the cells the coarse samples saw a thin sheet or gap cross: a fine sample
inside one reads as inside by half the field's change over a fine step; where
one passed between two fine samples of a line, the nearer reads as far inside as
it lay outside, unless a neighbour lies deeper inside than half a step, as beside
a solid's edge the line grazes, or a line up to three fine steps beside it lies
inside for two steps running, as beside a wedge too acute for the neighbours to
reach deep (a window cut through a thin shell, whose rim otherwise closes into
lumps a centimetre proud); and a sheet one sample thick stepping diagonally
across the lattice is joined along the faces its steps share. Its samples alone
leave it holed, its two faces closer than a vertex's placement can tell apart,
and its thinning end frayed into slivers and specks: the white fringe and the
hole along the top of the Moth's shins where the shell thins against the knee. Every other cell
contours whole. The gradients are then measured at the samples the contour reads
one at: the corners of every crossed cell that contours whole, the coarse
corners of every refined cell, whose unmeasured fine samples interpolate them,
and the measured corners of every crossed fine cell.

A cell's vertex is the point its crossings' tangent planes meet at. Before
measuring those planes, the bake brackets each zero along its sign-changing
lattice edge: the gradient kernel searches the edge whole, one walk of the field
in forward mode a probe, and the probe nearest the root gives its plane
(`SdfSampledLattice.SurfaceRows` and `AnswerSurface`; the search is
`SdfEdgeRoot`, which the host and the kernel both generate from one
definition). A linear estimate projected along its nearest normal can
land on a different face at a corner, giving the contour the wrong plane.
Synthetic edges in a refinement's transition ring and samples displaced to
close a thin sheet keep their lattice interpolation, because their surface
intentionally differs from the original field. Where every
plane passes through one point and two of them turn apart by more than thirty
degrees, the point is a crease or corner (a feature): it is solved again with a
bias only the planes' common null space feels, so it lies on the crease rather
than drawn a few hundredths of a cell toward the crossings' mean
(`SdfDualContouring.Place`). A crease that steps across the lattice
diagonally, a curved rim's or a tilted cut's, often lies just past the cell
that sees both its faces, in a neighbour whose own crossings see only one of
them: the planes meet outside every cell that sees them, and no vertex lies on
the crease there. A vertex clamped into its cell sits off both faces, and the
mesh steps from a base vertex millimetres inside a cone's rim straight up to a
side vertex, cutting the corner in a regular row of notches that shade as dark
teeth. So a convex crease up to half a cell past the cell is handed to the
neighbour that holds it (`HandOff`): that cell's vertex moves onto the crease,
which bounds the patch it holds, and the cell that found it keeps its vertex
inside itself (`BesideCrease`), on the side of the crease its crossings lie on:
clamped across to the other face, past the neighbour's crease vertex, it folds
the quads they share (the corners of boxes turned about an axis). Where that
point already lies on both faces, it moves onto the face its crossings lie
nearer and takes that face's normal, so the strip to the crease vertex lies flat
on the face rather than a millimetre off it, and a crease within a twentieth of
a cell stays its own, since handed over it would drag the neighbour's vertex
along the crease (`TouchedCrease`). A vertex taken past its cell instead lands
beside the neighbour's and folds the quads they share. A straight crease, whose planes the
mean-biased solution meets too, keeps that point past the cell, as does a
concave one. A point that is no feature and lies past the cell is pulled back
along the line from the crossings' mean, not clamped axis by axis, which would
pin it to the cell's faces and step the vertices along an unresolved edge into
a staircase aligned with the lattice. A merged piece of a refined cell that
measured nothing is placed the same way from its fine crossings' planes, solved
in its coarse cell (`MergedFeature`), so an edge keeps its line through the
cells around a refined run (a seam between two materials). Each quad splits
along the diagonal whose triangles turn least from their corners' normals,
leaving crease vertices out (`SdfContour`), and chooses again after the final
field correction moves vertices, so a quad beside a crease
puts its crease vertex in both triangles rather than joining the two faces'
vertices across the crease. A feature vertex takes its
normal from the crossings whose planes pass through it, as does a vertex whose
crossings all face one way (one flat face); any other reads the gradients the
lattice interpolates at it.

The planes meet on the surface only at a sharp crease. Where an edge is rounded
by a fillet, a chamfer or a rounding near the cell's size (a smooth blend's), a
cell whose crossings all lie on the two faces puts its vertex at the faces'
meeting line, proud of the rounding by up to a third of the rounding's radius,
while a neighbour with a crossing on the rounding puts its own on it, so a rim
steps in and out from cell to cell. So the bake checks every vertex no crossing
pins to the surface (`SdfContour.Solved`: one its planes drew more than a
twentieth of a cell from their crossings' mean, and every merged vertex of a
refined cell) against the field: a second points round measures the field's
value and gradient there, and a vertex more than a fiftieth of the contour's
finest cell off the surface moves onto it along the gradient, takes the gradient
for its normal and is no crease (`SdfMeshPathBake`, `softened=` on its line; on
the debug world about 100,000 vertices, 190 more dispatches and 0.8 M more
taps). The movement is bounded before any incident triangle reverses its
original facing (`ContourProjection`), including a check of the rounded float
position. An incomplete correction retains its original shading normal and
feature flag. Degenerate triangles have no original orientation to constrain.
A vertex the contour kept inside its cell beside a sharp convex crease
past it (`SdfContour.Beside`), which the field puts inside the solid rather than
proud of a rounding, moves onto the surface but stays a crease vertex: its quads
turn across the crease, and with its own face's normal the other face's quads
beside the edge shade up to 90 degrees off. A vertex whose gradient reads
shorter than a tenth of the field's typical slope across its surface stays where
the contour put it
(`KinkGradient`): the gradient's taps straddle a crease the vertex lies on, and
the value over that length puts the surface a centimetre or more off, at a
shell window's rim. The contour then splits each vertex whose quads face apart by
more than 25 degrees into one
vertex per side, each with the area-weighted facing of its side
(`SdfContour.SplitAtCreases`). Incident geometry determines this split even
when the field correction cleared a vertex's placement feature flag. A lifted
chamfer's corner meets its neighboring bevel at 31.4 degrees; the threshold
stays below that smaller turn so the corner does not blend across its rim.
A quad whose two triangles face apart past the split angle
splits into its triangles first, so each takes its own side's normal rather
than the whole quad taking one side's and its other triangle shading as a spike
of that side (the star points round the Moth's ankle bezels). A sharp edge
shades as the two faces meeting at it rather than as a band of blended normals a
cell wide, the band that serrated the test room's plates and frayed the Moth's
plate rims into pale and dark fringes. Pieces of the surface apart from the rest,
under two lattice cells across and a hundredth of the largest piece's quads, are
dropped: the specks a shell leaves where it thins to a knife edge (the top of the
Moth's shins). The inner band of the Moth's face opening still shows jagged
slivers at the fine spacing ([bake detail](../../../plans/open-items.md#bake-detail)).

The material is then sampled where a field hit would read it, at points lifted
half a millimetre off the surface, in rounds a job writes into its slot's
point table (`SdfMeshBakeBatch.PointRuns`, bound at World member
`sdfMeshBakePoints` in the slot's own World set) and `sdf-mesh-bake` samples as
points lattices (`SdfMeshMaterialCut`). The first round samples each quad's four
quarter centres and each vertex. A quad whose vertices agree keeps one material
when its quarters agree too, and splits into its quarters otherwise (each edge's
middle a vertex of the triangle across it as well, so no T-junction opens), so a
feature thinner than a cell that no vertex sees, a painted iris or pupil,
survives at half a cell. A quad whose vertices disagree is cut: each mesh edge
of its two triangles whose ends disagree is bisected over four more rounds for
the point its material changes, and each triangle splits along the line between
its edges' points, so a boundary between two shapes of one group (a nozzle's
glow disc in its bore) follows its true place to a thirty-second of an edge,
unbroken across triangles, rather than stepping in half cells. Where the
boundary runs along a crease (a raised bezel's foot or rim), each piece takes
its own edge end's normal at the boundary point, so the pieces shade as their
own faces rather than with a normal blended across the crease. On the debug
world the cut searches about 14,000 edges, adding about 480,000 points, 60
dispatches and 20,000 triangles to the bake. A boundary between two groups is
the meshes' crossing and no cut reaches it.

A dynamic group bakes in its slot's frame: its box, lattices and points are in
that frame, and `sdf-mesh-bake` reads every transform through the poses the
group's geometry hashed (`SdfMeshGeometryBuilder.Poses`: each slot it reads,
relative to its own and rounded like the geometry's key, after the turn that
takes a dynamic bound's world-axis offset into its frame), which the batch
stages after its points and each lattice's fourth row names. No sample reads the frame
the lattice dispatches in, so a body that moves while it bakes bakes whole, and
one geometry bakes one mesh on every boot of a device. Its mesh stays in
that frame and draws at the slot's live transform, and its draw names that slot
(`SdfMeshDraw.FrameSlot`, the draw record's `SdfMeshRecord.FrameSlotWord`), which the surface pass
writes into the visibility record so views places material layers in the body's
frame and reads its lanes; a static group's mesh is in world space.

A group whose shapes ride slots of their own beside the group's (a stamp-pool
blend group, each shape on its own slot) follows them as they move apart: once
its mesh is built, one more points round asks which slot wins at each vertex,
and the mesh keeps each such slot as a member, its offset from the group's slot
and the pose it was baked at, with each vertex's member (`SdfMesh.Members`,
`SdfMesh.VertexMembers`; the look entry's `SdfMeshRecord.EntrySkinWord` names them). Every read of a
mesh vertex carries a member's vertex through the inverse of that baked pose and
out through the slot's transform in the frame, the previous frame's for motion,
so a hinged part blended into a group swings with its slot. A cut or
intersection face rides the shape it shapes rather than the cutter. A skin bakes
once, at the pose its program arrived in, and each vertex follows its member's
slot from there. A cutter that moves alone is no member: it is an operand of the
group it cuts (`SdfInstanceRange.Operands`), keyed where it stands snapped to the
group's tier cell, and the group is planned again each time it moves a step
(`SdfMeshPathBake.Revisit`), its new mesh replacing the drawn one when it lands;
`world.counters sdf.mesh-inputs` counts those re-plans.

A finished mesh is merged before the library keeps it (`SdfMeshPlanarMerge`, the
first level of detail), since the contour leaves a quad a lattice cell on every
flat face and every pass that draws or traces the mesh pays for each. A region is
a run of triangles across shared edges that shade alike everywhere: one material,
one member, one normal bit for bit at every vertex, and every vertex within a few
units in the last place of a float of one plane. A vertex only its region names,
whose triangles close a ring about it, goes, and the hole it leaves is ear-clipped
again from the vertices about it, each ear certified by exact orientation tests on
the float coordinates, then flipped toward the region's Delaunay triangulation
where the circle test is certain. Every vertex on a region's outline stays, where
an unmerged neighbour, another region or the mesh's open edge meets it, so the
outline is kept edge for edge, no T-junction opens a crack, and the rasterizer
covers each polygon as it covered the quads. A straight run two merged faces share
keeps its vertices too: dropped from both sides, the geometry holds but the
rasterizer snaps the shared edge from other vertices, for one part in a hundred of
the triangles left. No vertex moves and none changes its normal, so a flat face
shades as it did; a curved surface, whose vertex normals differ, is left as the
contour made it. A retriangulated face interpolates depth with other rounding, so
where it meets a separately baked mesh a pixel at the junction may take the other
surface, as two coincident meshes' pixels do. The store keeps the merged mesh,
every pass draws it and the irradiance trace reads it, boxing a long thin triangle
in pieces so its hierarchy stays tight (`SdfMeshIrradianceScene`). On the debug
world the merge keeps about three fifths of the world residency's baked
triangles, of the stored set and of the mesh region, and a lobby frame's mesh
pass draws about two fifths of its former triangles; the done line counts what
it removed (`merged=`).

The disk store packs positions against each group's bounds within one 1024th of its contour-cell
diagonal, encodes unit normals as oct16 pairs, narrows indices and materials, and delta-predicts
attribute byte planes before zlib compression. Every chunk shares its group's position grid and
width so seam vertices decode identically. Load reconstructs the CPU query arrays directly from
the decompressed planes. Both backends draw six-float vertices with 32-bit indices and materials:
the compact GPU decoder cost more mesh and cascade time than that layout. Storage compression
does not require paying that decode cost in every vertex stage. Authored non-unit normals retain
their magnitudes.

The merged mesh then gets a chain of coarser levels (`SdfMeshCollapse`, `SdfMesh.Levels`),
each a triangle list over the merged mesh's own vertices made by half-edge
collapses. A collapse is taken only where three measured distances stay within
the level's error, one level for each doubling of it from a quarter of the contour
cell to 32 cells (`SdfMeshCollapse.CellShares`): every merged vertex to a level
triangle of its material whose interpolated normal there is within the level's
angle of its own (`SdfMeshCollapse.NormalDegrees`, 2 degrees at a quarter cell to
30 at 32 cells), every crease and material edge vertex and edge midpoint to that
line as the level draws it, and every new triangle's centroid and edge midpoints
to the surface it replaces. The level records the largest (`SdfMeshLevel.Error`),
and a level saving less than a quarter of the finer level's triangles is not kept. Glyph-bearing groups limit crease and material-edge
error to the largest bake-cell dimension divided by 8 while face interiors use the ordinary budget,
preserving counters and thin-stroke outlines even when glyph and housing share a
material. Without detectable features they retain the merged surface. The region lays each level's
indices after the merged triangles', and a raster pass chooses each draw's level
beside its box cull (`SdfMeshDetail`): a view the coarsest level whose error,
scaled by the draw and projected over the nearest depth of its box at the
frustum corner's sharpest projection, is at most one display pixel, keeping the
level it drew until that shows past 1.1 pixels; a shadow cascade the coarsest
within one of its texels. The draw pushes its level above its index and the
vertex stage starts at the level's first triangle, which the draw's record holds;
the surface pass reads the pixel's triangle as it does any other. Glass, a draw
with no host box keep the merged mesh, the irradiance trace reads the coarsest
level within its error, and `world.detail` with a level number draws that level
everywhere for comparison. Every copy of a shared mesh chooses its own level, so a
far copy draws the coarse level its own pixels allow whatever tier the nearest copy
asked for; `world.residency`'s selection line counts the triangles each pass draws
at each level.

A body straddling a portal whose counterpart stands in the same world is drawn
on both sides of it (`WorldPortalStraddle`, `SdfSlotClip`). Each draw riding
the body's slots is clipped to the front of the glass it straddles, and gains a
copy carried through the pair's rigid motion and clipped to the front of the
counterpart's glass. The draw record carries that rotation quaternion,
translation and uniform scale (words 33 to 40), which every resolved world position and normal goes
through last, and the world-space clip plane (words 41 to 44,
`dot(n, x) + d`, all zeros for none), which the mesh and shadow vertex stages
write to `SV_ClipDistance0`. Vulkan devices are created with
`shaderClipDistance` for it. Only stamp-pool bodies are covered: a catalog
avatar or a prototype mesh draw is still drawn whole on one side. The frame
that carries a body through such a door reseats its slots' history, so
reprojection never reads the 6 m jump as motion. The presentation query field
the chase camera clears against leaves out every portal door's glass
(`WorldPresentationField`), since the glass fills the opening a body walks
through, so a body standing just past a door has no glass behind it. A chase
camera whose boom passes through a same-world door's glass stands past the
counterpart's glass instead (`WorldPortalStraddle.CarryBoom`), looking back
through it at the body.

The tables keep each mesh at the words it was first placed at
(`SdfMeshRegionArena`: a reserve of draw records, then each mesh whole), so a
frame whose bodies moved packs only its draw records (`SdfMeshRegion.WriteDraws`),
and a frame where a group's mesh lands writes the records and that mesh alone.
A mesh no draw names any more stays where it lies, so a body that leaves the
world and returns finds its meshes placed and writes nothing for them; the arena
packs again only once those words outnumber the named meshes' words and 32 MB
(`SdfMeshRegionArena.RetainedSlackWords`).
Placed meshes never land in a frame's upload: they stream through the
residency's background GPU work (`SdfWorldTables.MeshLanding.cs`, a client of
`SdfGpuWork`), in jobs of at most `SdfGpuWork.MostUploadJobBytes` under that
service's byte, host-time and GPU-share budgets, each a rate of the device's clock
(`IGpuDeviceContext.Time`: wall time on a host, a clock a device-free law steps by
frames; `SdfGpuWork.UploadBytesPerSecond`), so a slow or throttled frame lands as many
bytes a second as a fast one, the meshes the views see largest
first (`SdfMeshDemand`). A draw whose mesh is still owed keeps its producer row as an absent
record until its last job has completed, so a boot, a relocation or a body whose
meshes all arrive at once fills in from the cameras outward over several frames
rather than staging every word in one upload. A mesh that replaces one a draw
already reads never makes its draw wait: the bake names it to the tables ahead
of the draws (`SdfWorldTables.NameMeshesAhead`), it lands beside the mesh it
replaces, and the draw names it only once its words stand
(`SdfWorldTables.MeshStands`). A list with more draws than the
reserve doubles it and moves only the meshes whose words the grown reserve takes,
writing them in that frame's upload with the records that name them
(`SdfMeshRegionArena.Moved`); a body that straddles a door draws twice, so a list
outgrows the reserve wherever bodies stand. Every mesh is owed again only on the
first list and when the arena packs; a region that grows, to
its need plus an eighth, takes the words it held without waiting for the device: the
next upload clears the new buffer and copies the old one into it on the GPU,
and the old buffer is disposed once that upload has completed. The bake keys each group by its
geometry (`SdfMeshGeometryBuilder`), a 128-bit hash of what determines its
surface independent of where its program places it: its instructions, a convex
polygon's, sweep's or path's side-table values in place of the offset its
program packed them at, its shapes' materials by their place among the group's
materials, a static group's bound, a dynamic group's bound radius, its
transform into its own slot by that role rather than the slot's number, a
transform into any other slot by that slot's pose in the group's frame (rounded
to a millimetre and to a 16384th of each quaternion component), and the lanes a
lane erosion reads. The other slots' poses matter because the stamp pool emits
a blend group as one instance on its first shape's slot (or the creation's
root) while each of its shapes rides its own slot, so the frame's transforms,
not the instructions, place and turn every shape after the first. A world
group is keyed by every instruction outside an instance, the transforms ahead
of its first shape included, and by the frame's reach, the box it bakes over;
a group whose bound passes the reach is keyed by the reach too. A dynamic group's bound center is left out, since
it is offset along world axes by the body's pose when the program was emitted.
The key is taken when a program arrives, from that frame's transforms, so a
group whose shapes move against one another afterwards (a part follower) keeps
the mesh of the pose it was keyed at. A program rebuild keeps every group whose geometry held, and a dynamic
group whose form held (`SdfMeshGeometryBuilder.Form`: its geometry without the other slots' poses), so a body
standing in another pose when something else in the world changes keeps its skinned mesh. An operand's snapped pose
stays in the form, so a group a moving cutter cuts keeps only a mesh cut where the cutter stands. A geometry whose bake found no surface is recorded as such and never baked again in the
run. A responding static placement registers the palette of every creation it can show
(`WorldPlacementStamper.EmitStatic`), so a response changes no other group's material ids. Every
meshed group is stored by its geometry in an `SdfMeshLibrary` every residency of
a presentation shares (`WorldScreenBinder.MeshLibrary`), so geometry that comes
back (a body that left the world and returned, an instance at another index) or
arrives from another world (a body crossing between the debug world and the
garden) takes its mesh rather than baking again, its triangle materials
renumbered by place when the program numbers the group's materials otherwise.
The World's library also keeps every mesh it stores between runs, in the
`meshes` device cache (`SdfMeshStore`, `WorldCacheRoots.Meshes`, held to
8 GiB, a set at a time: each bake identity's entries are one directory, removed whole,
least recently used first, by the caches' one retention, `CacheRetention`), keyed by the group's
geometry and the bake's identity (`SdfMeshBakeIdentity`): the bake kernels'
bytecode and the code the bake runs, the IL of every method its own code reaches
across the `Puck` assemblies with the layouts of the types they name
(`SdfMeshBakeClosure`), so an edit outside what the bake runs, or a build in
another checkout, keeps every entry. A start that bakes groups logs why in one
line (`[sdf.mesh-bake] miss … identity … unchanged` or `… new since …: … changed`,
naming the kernel or the code members that differ). A program's group the store holds loads
from disk on the thread pool instead of baking, so an unchanged world reboots
without baking and a changed creation bakes only its own groups; an entry that
fails its checksum, names another key or is no mesh is refused by name
(`[sdf.mesh-bake] group … store refused: …`), deleted, and its group bakes.
The bake can resume from a lossless simplified mesh or contour when only a
later stage changed. Contouring can also reuse samples for an unchanged
lattice or point request. Run `puck mesh identity --against <dir>` to compare
stage identities and read the bake's `checkpoints` counters to see actual reuse.
The store is presentation's alone: no simulation state reads it.
Only new geometry bakes. The bake reports its residency, groups,
dispatches, samples, groups loaded, triangles, vertices and wall time on stderr
when it starts and finishes (`[sdf.mesh-bake] start residency=… baking=…
loading=…`, `done residency=… loaded=…`). The start line names its cause
(`program`, a new program; `resample`, a moved sampled field's readers; `promote`,
a reader's waiting successor) and the first groups it began (`begun=[selector/
slotN or unionN/bake or load, …]`), so a group that bakes again and again names
itself. Work that joins a bake still running prints no second start line: when it
begins groups as bakes, the bake prints `[sdf.mesh-bake] grow residency-id=…
groups=… baking=… added=… cause=…` with the bake's whole count of groups begun as
bakes so far, and the bake's one done line covers the joined work too. The CLI
that launched the World reserves a ready World's open bakes from these lines
([host admission](../../../reference/cli.md#puck-leaseshared-machine-work)).
It counts a batch as work when the background work takes it. A batch remembers
the bake that took it and holds its slot until its samples are copied off, so no
view's coming or going strands it. A batch handed back unanswered returns its
lattices to their groups, which dispatch them again. The line reports a lattice
the GPU sampled for nothing (its group retired while it flew, a failed decode or
readback) as `discarded`, GPU work spent for nothing, and one handed back before
it was sampled (a recording deferred for room, the tables disposed mid-bake) as
`returned`, so `samples` less both counts the samples that answered. The done line's
`gpu-work=[…]` field counts the jobs, their measured GPU time, the wall time a
job was in flight and the share of it the GPU spent on them, and the steps
taken inside the host's wait with the jobs they submitted (`services`,
`service-jobs`). Until a group's
first mesh lands, the group draws nothing.

The walk merges the world-segment list with the selected instances' ranges and
has no second path: a program with no instance lists every segment as a world
segment. A second walk beside it, a linear one over every segment chosen by a
program-uniform flag, is a hazard: NVIDIA's Direct3D 12 driver on Turing takes
it for instanced programs too, while Vulkan on the same hardware does not, so
every group samples the whole program. A group lying under a
larger neighbour (an axis line on the floor, a wall of the test room) then bakes
empty, and quads take their neighbours' materials.

### Terrain source tiles

A static relieved creation larger than one tile emits one static instance per
cell of a world-axis grid (`WorldPlacementStamper.SourceTilesOf`), each the
creation's field cut by the cell's box grown into its neighbours, so each is
its own group, demanded, baked at the tier its demand chooses, kept and
evicted like any group. Neighbours overlap and each tile is closed on its own
([the seam rule](../../../plans/streaming-and-memory.md#the-source-tile-and-its-seam-rule)).
A tile holds only the shapes whose boxes, grown by their blend's radius and
the relief's amplitude, can change the sign of its field: an
intersection-family shape reaches everything accumulated before it, so it is
never left out. Its closing face takes the palette slot of the first shape
that adds solid to it. Only a tile whose own cell can hold surface is emitted,
its box the hull of the eighth-edge cells that can, grown by the overlap: the
copy's drawn field's affine enclosure over a box must admit a zero, tested
down an octree so a box proved wholly solid or wholly air drops every cell
under it (`WorldPlacementStamper.SurfaceOf`). The same descent certifies the
copy's solid core, the widest ball about its origin that reaches no cell left
open (`SdfSolidCore`), which the first tile carries (`SdfInstanceRange.Core`):
the bake's demand counts no demand point a core hides a box from, so ground
past a body's horizon bakes nothing finer than what no view asks. A closed
tile's planned box is its own box, not its sphere's cube (`SdfMeshBakeGroup`),
so its demand is measured to where it is. What tiles still owe is in
[the terrain pass](../../../plans/terrain-pass.md#what-the-bake-needs).

### A region cell in two rounds

A region cell is one the final lattice refines only because a region asks for
detail there (a member's declared detail, a union member finer than the
lattice, or a gap narrower than a cell between two members' flat faces), with
no thin sheet or second patch the coarse samples caught in it. The surface
crosses only a few of its fine cells, and many region cells it never enters at
all, so a region cell measures in two rounds (`SdfSampledLattice.RefineNear`):

1. **The first round** halves each axis with an even split of at least four
   and keeps the whole split on the other axes. Its samples are the corners of
   the resulting sub-cells.
2. **The second round** measures, at the full split, the sub-cells the surface
   can enter. Every other sub-cell interpolates its corners, as a cell of a
   coarser stride interpolates its stride cells.

**The sub-cell test.** Inside a sub-cell with sides hₐ, the bound on trilinear
interpolation error is one eighth of the sum of hₐ² times the field's largest
second derivative on each axis. The first round's second differences estimate
these terms. A sub-cell stays interpolated only when every value measured in
its closed box lies on one side of the surface (each below `SureInside`, or
each above zero), and the smallest magnitude among them exceeds half the sum
over the axes of the largest second difference about the sub-cell's corners.
Those values are its eight corners and any finer sample a neighbouring cell
measured on its faces.

That bound is four times the smooth field's error estimate. The factor is what
a sheet thinner than a fine cell needs. Its field kinks between two
first-round samples at distances d₁ and d₂ from it, which gives second
differences of 2d₁ and 2d₂ about them. Half the larger, max(d₁, d₂), is never
less than the nearer sample's value, min(d₁, d₂) − t/2, so the sub-cell
refines wherever such a sheet passes, as the full split's sample between the
two samples would catch it. A plane refines only the sub-cells it crosses, and
the test is free of the field's scale, so a scoped or flared field that is no
true distance reads the same.

**A gap region's cells.** A gap of width w between two solids' faces is the
sheet's mirror image: between two inside samples its field rises to w/2 at the
gap's middle plane. Alone, that kink bounds the sub-cell as a sheet's does. In
a stack (planks, slats, panes), each solid's field kinks the other way at its
own middle plane, and over the first round's spacing the two kinks can cancel
in a second difference, so the sub-cell reads as flat and far from the surface
while the gap's air crosses it. A gap region carries its support, the box
between the two faces widened by half the gap's width on each side
(`SdfLatticeRegion.Gap`), so a gap region's cell measures every sub-cell that
support may meet (`GapSupport.Meets`, the same test `Plan` uses for a whole
cell), and the second-difference test decides the rest of the cell, where only
ordinary surfaces lie.

**Invariants.**

1. **`CloseSheets` never reads or closes an interpolated sample of a two-round
   cell.** Its first pass closes measured samples only in cells `Refine` saw a
   thin sheet cross (`m_thin`), and every such cell is essential and keeps its
   dense grid. Its slit pass visits the measured samples of both rounds that a
   cell of `MarkCells`' mixed plane holds (a sample no such cell holds has
   neighbours of its own sign only), and it reads a face only when every corner
   of the face is a coarse or measured sample, so it passes every face with a
   corner in an interpolated sub-cell. Both passes read the values beside a
   sample through `FineValue`, which interpolates an unmeasured place from the
   stride cell its finest holder names: in a two-round cell, the sub-cell
   itself where the second round left it interpolated.
2. **Bound regions never take the two-round path** (a glyph's, whose samples
   prove nothing between them). Neither do essential cells (a thin sheet or gap
   the coarse samples caught, or two patches), the thin split's reach, a cell
   sharing a face or edge with a thin cell, nor a cell whose split leaves every
   axis in one round. One predicate in `RefinePlanned` decides it from the
   plan's per-cell masks, and the plan marks every cell a bound region holds. A
   gap region's cells take two rounds, and their samples are counted apart
   (`FineCauses.Gap`).
3. **Every fine cell the surface can enter has all its corners measured, to
   the sub-cell test's bound, and `MarkCells`' superset stays a superset
   whatever the test decides.** A fine cell lies in exactly one sub-cell, which
   stays interpolated only where its measured values put the surface farther
   away than the bound. Every fine sample's value is still a measured one, or a
   sum of measured values in its coarse cell's closed box by weights of one
   sign summing to one: an interpolated sub-cell's corners are first-round
   samples of that cell. `MarkSignBlocks`' argument holds because a two-round
   cell's sign blocks are a whole number of its first-round stride, so each
   holds whole sub-cells.

**What enforces them.** One test decides every sub-cell
(`SdfSampledLattice.RefineNear`), and a gap region's support adds the
sub-cells it meets. One door interpolates an unmeasured place: `StrideHolder`
reads each holder's sub-cell mask. One shape (`NearShape`) gives a two-round
cell's sub-cells along each axis and its mask's layout, a bit each in a run of
words (a gap cell's split of 32 holds 4096 sub-cells), and every reader of a
mask takes its sizes from the shape. One accessor gives the widest stride a
cell interpolates at, and `SignBlockSide` and `ForgetSigns` both read it.
`SurfaceRows` and `Contour` refuse a lattice whose second round is still to
choose, so no region cell contours undecided. `MarkSignBlocks` reads every
measured value into each interpolated sub-cell holding it as it reads the sign
blocks, and counts a sub-cell whose closed box holds both signs as one the test
passed over (the missed count of `SdfSampledLattice.NearCells`), whatever the
sign blocks' size.

**Admission.** `SplitOf` bounds the plan with a common-stride grid on each
axis. The cell's local strides and both sampling rounds use subsets of that
grid, so the reservation can narrow to the measured samples once the second
round is chosen.

**Shared faces.** Curvature sets a member region's split on its reference
axis. `Needs` converts every request to per-axis minimum splits for both
admission and local stride selection. `NarrowFaceGrids` decreases strides
until the grids on each shared face are nested, including each round's grid.
`StrideHolder` then chooses the finest available interpolation grid on the
shared axes. `NumberPlace` assigns samples in cell and sub-cell order, and
`FineSlot` finds them in the sparse grid of any holder that measured them.

What still measures in proportion to volume (thin and patch cells, the coarse
level, the split a plan buys, the transition ring) is open work in
[field programs](../../../plans/field-programs.md#the-sparse-final-lattice).

### Floors, eviction and one placement per world

`world.residency` arms selection marks for 128 uploads. Read it again after
at least eight stages and completion of the marked slot. Each pass marks
every eighth stage. The selection line aggregates the latest marks by
pass across views (`SdfWorldTables.ObserveSelectionMarks`). It gives
submitted triangles by level and bake tier, staged draws per tier and
the placed bytes no pass selected. A view counts each emitted cluster at
its own level. The mesh counter details also give commands before instancing
as steps and triangles as texels per level.

On a marked stage the opaque pass reads the final target. Its `pixels`
count excludes misses and hits beyond the far distance. `subpixel-hits`
counts those pixels won by triangles projecting to less than one render
pixel of area with every vertex beyond the near plane. `unseen-draws`
and `unseen-triangles` count submitted rows that won no pixels and all
their triangles. Take timings outside this survey window.

A group's floor is its coarsest rung. A group arriving in view with nothing to
draw plans its floor first, starts its demanded tier once the floor lands,
keeps the floor while detail draws (named ahead so its words stay), and falls
back to it at once when the region refuses its detail
(`SdfMeshPathBake.Floor.cs`). A group arriving out of view plans its demanded
tier at once and keeps no floor (`SdfMeshPathBake.Tiers.cs`), since a floor
there is about a quarter more work before its detail and no view waits on it;
a refusal there falls back through coarser tiers instead. The floor line
prints floors shown, pending, empty and kept, groups with none, evictions and
their bytes, holes in reach and the frames that had any, and floor bytes by
class, in logical words.

The ladder runs past the floor: a group whose demand asks a rung past its
floor bakes a lattice of that rung's cell and keeps no floor beside it, and a
rung there that meshes nothing steps down toward the floor. The bias does not
reach those rungs. At a fresh boot at full display size the fixed classes left
detail so little that the bias stood at its ceiling, and a bias past the floor
then drew the painting room's plaques as bars, so `SdfMeshTier.Demanded` holds
it to the floor and the room has to come from the fixed classes.

A scene shown through windows alone is weighed and lit by its largest window
(`WorldRoutedScene`'s frame takes its windows' `WorldRoutedWindow.DisplayShare`
and `WorldRoutedWindow.IndirectLevels`). A world's shadows give every layer
back once no upload decides them and no pass binds them for
`SdfWorldShadows.UnseenSeconds`, served from the residency's upkeep, so a
world no view shows stops holding them although it submits no upload. An
anchor no view has read for `SdfWorldShadows.AnchorKeptUploads` uploads gives
its layers back, pressure or not: that period lies past the slowest rate a
view renders at below the display, so an anchor a rated view reads every few
uploads stays, and device room is no reason to keep more, since a device
allocation is charged to the process's commit as host memory is.

A world is resident once however many residencies draw it. Four mechanisms
make it so, each closing a way the same mesh could be held twice:

- **One region.** Every residency on a device names its meshes in one mesh
  region (`SdfMeshRegionStore`) and keeps only its draw records, so a mesh
  several of them name is placed, landed and held once.
- **One demand for a shared scene.** Each routed scene selects mesh detail
  from its `SdfDisplayDemand`, which includes the fitted cameras of its seats,
  windows, and sky layers. A scoped scene in the same coordinates can include
  the host scene's cameras through `SdfFrameContent.BorrowedDemand`.
  The mesh library shares each geometry and tier across scenes.
- **A renumbered mesh is its materials.** A mesh taken into a program that
  numbers its materials otherwise shares the first mesh's geometry
  (`SdfMesh.GeometrySource`) and is placed as its triangle materials alone
  (`SdfMeshRegion.PlacedWordsOf`); its draws read the first mesh's vertices
  and indices.
- **The library knows what it let go of.** The library's budget bounds what
  it keeps alive, never what it knows: a take of a geometry its cache let go
  of finds the mesh a residency still holds (`SdfMeshLibrary.Revived`)
  instead of decoding the store's entry into a second one.

What is placed once is placed small. A vertex in the region is three words
(`SdfMeshVertexGrid`): each position a 21-bit code an axis of its whole mesh's
box and its normal a 16:16 octahedral word. The store keeps the same codes
and the published mesh's own planes are conformed to them
(`SdfMesh.NativeCopy`), so the region, the store and every host reader hold
one form, and the probe trace's bottom levels read the codes' high halves in
place (`R16G16B16A16_SNORM` through the section's header). For a closed mesh
of `T` triangles (about `T/2` vertices) whose levels halve the triangles at
each doubling of the error (about `2T` levelled triangles, an index word a
corner and a material word each), the vertices take `1.5T` words where six
floats a vertex would take `3T`, so the mesh's region words are about `9.5T`
rather than `11T`, a seventh less, and every landing's upload bytes with them.
The indices and materials hold the rest.

Detail is also given back by time and by a backlog. A group keeps a tier
finer than its demand asks for `SdfMeshTier.SpareKeptFrames` while the budget
has room and is then planned at the tier its demand asks, so what a viewer
walked away from stops standing in the region. The keep counts only up to the
tier decision that last found the rung its demand selects moved
(`SdfMeshTier.Of`), so a still view keeps every tier it draws until the
budget presses and a settled scene owes no giveback; `world.residency`'s
`spares-given` counts each giveback. Under pressure the spare tiers hold the
bias only while giving them all back could bring the draws under the budget
(`SdfMeshPathBake`'s tier decision), so a backlog that could not no longer
keeps the pool over a lowered limit for as long as its bakes take.

What gives way in the mesh region is decided in one order, in one place
(`SdfMeshRegionArena.Plan`): the floors named ahead are placed first, so a draw
that falls back finds its floor standing; then the meshes the draws newly name,
highest priority first whenever their words pass the room the limit leaves
(`SdfMeshPriorityOrder`, counted as `priority-plans` on the mesh-store line);
then the products named ahead. A draw's mesh that finds no free run takes the
placed products' words, largest first, before it is refused (`displaced`), and
a floor is never taken. A plan gives a placement only through the arena's one
placing door (`TryPlace`). The priority is the store's one measure
(`SdfMeshRegionStore.MeasureUse`), which the landing order ranks by too: each
residency measures its own rows in its own staging, every mesh its staging
newly names before that staging's plan ranks anything, so no mesh is ranked
unmeasured, and a plan outside a staging (a bake naming meshes ahead) ranks by
what each residency last measured. A body's dormant looks (a form no look names)
wait in the library and the store rather than the region; the form a body's
look names while the body still draws another is named ahead, lands, and
takes the draws once it stands (`SdfMeshPathBake.Forms.cs`), and bodies
wearing one look share one bake of it. The forms line prints the dormant forms'
bytes held outside the region (`forms-dormant-bytes`) and the held forms' bytes
named ahead (`forms-held-bytes`).

The irradiance volume stores the levels its frame measures alone
(`SdfFrame.IndirectLevels`): a world behind a glass that reads its far level
holds a quarter of the medium tier's slots, in its volume, its device tables and
its hit cache. A residency parked for `SdfResidencyParking.ForgetLightingSeconds`
gives its measured volume back too (its probe cache, volume words and trace
scene, all host memory), and a wake after that lights the world from nothing.
A bake group's admission promises what its sampled lattice and its refinement's
plan hold, and only while the room left still holds its lattice's share of its
refinement and a readback window; the plan counts the fine samples the
refinement will measure (`SdfSampledLattice.Plan`), the group narrows to what it
holds, and its refinement waits in one queue for every bake in the process,
holding its lattice and no worker, and takes the lattice and that count only as
the queue's door starts it (`SdfMeshPathBake.Refinement`), narrowing to the fine
samples it measured once it has them; a lattice whose region cells take a second
round holds the plan's count until that round names its own. Admissions stop
while a refinement waits for room, and no bake worker waits on the account
(`MemoryAccount.NeverWaitOnThisThread`): a store read it has no room for is
read again later. A bake's readback is promised as its lattices are taken,
not whole.

### The mesh region's mapped backing

The store, the arena, growth and carry, and the shader word door are single.
`GpuQueueTimeline` has one native completion object per device generation
(`DirectXQueueTimeline`, `VulkanQueueTimeline`), and `GpuRetirementQueue`
releases only the completed prefix of what it holds, with
`SdfWorldTables.ServiceMemoryTrim` polling it even for a hidden residency.
`GpuBufferPages` alone issues the writable-page leases every write, landing
slice and `MeshStands` check carries, so a stale proof restages rather than
publishes. `GpuMemoryPool.Trim` frees empty blocks under pressure and marks
live ones for release at their last return, reached through
`IGpuMemoryOwners.TrimRequested`, and released residencies retire through
`GpuDeviceRetirement` on `GpuRetirementQueue`.

The frame thread never makes a device memory block. A native block allocation
(`ID3D12Device::CreateHeap`, `vkAllocateMemory`) takes 10 to 66 ms on an RTX
2060 near its budget, so the paths that run on the frame thread and can wait a
frame defer block creation (`GpuMemoryProvisioning.Defer`): the store's growth
and fit, the probe scenes' upload, and a background job's recording until it
consumes state. There, a placement the pool has no room for is refused as
deferred (`GpuMemoryRefusedException.Deferred`) while the provisioning thread
makes the block, and the caller asks again once it lands. A mapped growth asks
for all the room its burst of chunks needs at once (`GpuMemoryPool.EnsureRoom`,
`IGpuMappedBuffer.EnsureRoom`). A deferral holds the store's growth to what the
region holds without pressing the bakes' budgets, and a mesh named ahead keeps
the draws of the mesh it replaces until its chunk is backed. A deferred block is
still admitted on the placing thread, so the payer's reservation and admission
scope judge it as they would a block made there; only the native allocation
moves. Every pool makes a block off its lock, so a slow allocation holds up no
other thread's placement, and its teardown waits for the allocations still
running. An emptied block is kept for reuse until it has stood empty for
`GpuMemoryPool.IdleSeconds` or a trim runs, so the resources an arrival frees
and places reuse blocks rather than making and freeing them; a kept own block
is taken only by a resource that fills at least half of it. A staged region's
flush whose staging is refused or deferred throws after keeping its words
owed, so no caller takes them as copied (`GpuRegion.Flush`).
`world.counters gpu.blocks` counts blocks made on the placing thread and on the
provisioning thread, deferred placements and releases by cause.

A mapped destination (`IGpuMappedBuffer`) is created through
`IGpuBufferFactory.TryCreateMapped`. On Direct3D 12 that is
`DirectXGpuMappedBuffer`, available at reserved resources tier 2 or above: one
reserved buffer of the region's `GpuRegion.MostBytes` whose 1 MiB chunks map to
runs of tiles in the heap arena's tile-only heaps (`DirectXHeapArena.PlaceTiles`),
each run admitted and counted like any heap range. It maps and unmaps chunks
through the queue door and returns a chunk's tiles only after its own fence
passes the unmapping. A `GpuRegion` created mapped grows by mapping chunks and
shrinks by unmapping them, with no carry and no replacement. The mesh region
fits its chunks to its placements (`SdfMeshRegionStore.Cover`), so a forgotten
mesh's chunk leaves the pool wherever it lay, and the probe scene grows in
place.

On Vulkan a device with a sparse-capable queue enables both sparse buffer
features (`VulkanLogicalDeviceFactory.FeatureIndicesOf`). Its mapped destination
(`VulkanGpuMappedBuffer`) is a sparse buffer whose 1 MiB chunks bind runs of the
arena's page blocks (`VulkanMemoryArena.PlacePages`) through
`VulkanLogicalDevice.QueueSparse`, which the queue's door issues, queued between
two signals of the device timeline, before anything it hands over. A chunk's
pages and the buffer itself are released only through the arena's sparse
retirement (`VulkanMemoryArena.RetireSparse`), behind the device timeline's
value for the bind that let them go. The streaming plan's
[sparse backing design](../../../plans/streaming-and-memory.md#sparse-backing-design-for-review)
holds what is still to qualify on hardware.

## The shadow cascades

`SdfMeshShadowCascades` is one indexed set of entries, each a light camera for a
shadow role: the key light's (the slotted directional light that emits the most,
the primary role) near and far entries, reaching 16 and 120 metres (or the far
distance) from the eye in every direction, the secondary role's one entry over
40 metres, and the key light's distant map. Each entry is a square centred on
the cell of a grid of an eighth of its reach that the eye stands in, its half
extent the reach plus the most an eye inside the cell lies from its centre, its
plane's centre snapped to a whole texel, with casters up to 200 metres past it
toward the light. A world authors the reaches as
`render.shadowCoverage { near, far, casters }` (`SdfShadowCoverage`, carried on
`SdfFrame.ShadowCoverage`); each entry spreads the same texels over its square,
so a longer reach coarsens its texel in proportion, and `world.budget` prints
the coverage with each entry's texel. A turning camera moves no entry, and a
walking one moves an entry only as it crosses a cell.

A world has one set of shadows, its residency's (`SdfWorldShadows`), drawn by
the residency's per-frame upload ahead of every view's submission and read by
every view; no view's graph holds a shadow pass or a shadow depth. Views whose
eyes share a near cell read one anchor (its near, far and secondary entries); a
view elsewhere takes an anchor of its own, up to eight, past which it reads the
nearest, so a world shown on many screens pays for each place once. The
distant map is one for the world. The shadow pipeline
(`SdfMeshRasterPass.ShadowKey`) draws with the mesh pass's layout and triangle
pull, an orthographic vertex stage along the light (`sdf-mesh-shadow.vert.hlsl`)
and a fragment stage that writes no colour, into `D32Float` depths cleared to
zero. The depth is reversed and linear, one at the entry's near plane and zero
at its far plane, so the surface pass samples it (`sdfMeshShadowCaster`) and
decodes the caster's light-space depth as `far - depth · (far - near)`; a texel
nothing was drawn into reads as the far plane. K holds each role's visibility
and its entries' coverage of the point; views takes the probes' answer where the
coverage falls short of one.

Every entry is 2048 texels a side at the `high` shadow tier, 1024 at `medium`
and 512 at `low` (`SdfViewQuality.ShadowResolution`,
`WorldFramePresenter.ShadowResolutionOf`), taken from the quality of the view an
anchor is centred on; the pass block's `meshShadowTexels` carries the size to
the surface pass. A view whose quality skips shadows takes no anchor.

The entries are cached. Each is drawn whole only when the light turns past the
entry's tolerance (`farShadows.turnDegrees` and `distantShadows.turnDegrees`
where authored, otherwise the turn that moves the shadow of a caster as tall as
the entry's reach by a quarter of the penumbra the surface pass draws for it and
a texel besides, `SdfWorldShadows.PenumbraShare`), its eye crosses into another
cell or its texels change; between those, an entry draws again by rectangles
what changed. A whole redraw is drawn in shares, and
the world schedules every entry's shares together under one vertex budget an
upload (`SdfWorldShadows.UploadVertices`), each entry's shares sized by the
vertices its last redraw measured and never fewer than the far rate's period
(`farShadows { hertz }`, `SdfFrame.FarShadows`, while `world.rates shadow-far`
is on) or the distant map's `frames`. A world first shown fills its shadows
over a few frames, the far entry first, then the near, secondary and distant.
A standing entry's redraw draws into a pair of layers lent from the world's
spares, which takes the entry's place when its last share lands, so receivers
always read a complete layer through the camera it was drawn from. `world.rates
shadow-distant off` redraws every entry whole on every upload, the comparison
for the cache's worth.

Between whole redraws the near, far and secondary entries follow what moves.
Every draw record a staging changes, and every row naming a look entry it changes, reports the box it held and the
box it holds (`SdfWorldTables.NoteMotion`); a change that stays within the finest standing
entry's texel of where the entries last judged it stops there, and each entry
judges the rest against where it last drew the caster, in its own texels, and
once it has moved a texel across the plane
or along the light, owes the rectangles where it was and where it is, merged
into at most four. A box bounds only a caster that keeps its shape: a record
that changes its mesh or clip plane (a bake group's tier swap draws another
surface in nearly the same box, `SdfMeshDraw.Reshapes`) or whose vertices move
inside a standing box (a displaced draw) owes where it was and where it is
however little its box moved. The upload clears each rectangle and draws every caster in
its box again through a viewport of its own, from the camera of that rectangle
of the plane, so its texels land where the whole entry's camera puts them. A
still world draws nothing; a swaying blade that moves less than a texel draws
nothing; the far entry draws its rectangles at its authored rate. `world.rates`
counts each entry's whole redraws (`shadow-<entry>.static`), shares
(`.share`), rectangle redraws (`.live`) and holds (`.held`), once per world
upload, and `world.residency`'s `shadows` line prints the shadow work's GPU
time, that time by the step it went to (`gpu-steps`: a drawing's selection of
its casters, the depth layer's raster, the exit layer's, the block bounds'
reduction, the optical layer and what no step named, each a mean over the
measured uploads), the anchors and each entry's state, with its last whole redraw's measured
triangles and what ended its holds.

### The distant shadow map

Past the far entry, a world or a device's quality row may add a distant shadow
map (`render.distantShadows { reach, texels, turnDegrees, frames }`, a quality
preset's `distantShadows`; `SdfDistantShadows` on `SdfFrame.DistantShadows`).
It is the set's fourth entry (`SdfMeshShadowCascades.DistantEntry`, the primary
role), so a receiver no near or far entry holds takes it before the probes'
answer, and its texels are its own (the pass block's `meshShadowTexels` carries
a size per entry), so a reach of a kilometre costs the near and far entries no
precision. A view's shadow tier halves its texels as it does the entries',
down to 256. It draws only the static scene (`SdfMeshDraw.IsStatic`, derived
from the draw: never a skinned or displaced draw, which moves without its record
changing; the selection rejects a record carrying `SdfMeshRecord.DynamicFlag`),
at the coarsest level whose error fits its texel, and spreads each whole redraw
over at least `frames` frames (`SdfDistantShadows.Slices`), more where its
measured work asks. It follows no motion: between whole redraws it follows only
its casters' changes. The tables' staging names each change to a static caster
once (`SdfWorldShadows.CasterChanged`): a caster added or removed, one whose
world placement, shadow flags, clip or mesh changed (`SdfMeshDraw.SameCaster`,
which leaves out a bake group's tier swap and what only addresses a draw: a
copy's roster position, slot, keys and palette offset), a static copy whose
pose moved while its record stood, and a landing the map may have been drawn
without. Each owes the rectangles of the box the caster held and the box it
holds, drawn as the other entries draw theirs, so a construction edit or a
thinned copy redraws its own part of the map. A tier swap, an eviction and a
moving body owe it nothing. A caster's box is read from its draw, whose matrix
a static copy keeps as the pose its root row holds; a mesh with members, which
the host cannot box, owes the whole layer, and rectangles expected to cost more than one upload's
rectangles may (`SdfWorldShadows.RectangleVertices`) are drawn instead by a
whole redraw spread over its shares.

A shadow handoff (`SdfShadowHandoff`) is a pass value: while one runs, the
outgoing light fades from its stable slot's cascade by the handoff's weight, and
the incoming light, which holds no cascade until the handoff retires and it
takes the slot, lights unshadowed. Neither the fade policy nor a live handoff
plans or allocates anything.

Indirect light is the irradiance volume
([the irradiance volume](lighting-and-shading.md#the-mesh-paths-irradiance-volume)),
which views reads at the tier `world.indirect` and the quality preset ask for
(`SdfWorldResidency.IndirectTier`).

## Frames in flight

The host keeps producing frames while the GPU finishes earlier ones. Each
view's node has its own frame slots, as every render-graph node does, and the
residency's tables keep a **two-deep upload ring** (`FrameRingSize = 2`). Each
upload slot owns its own command pool, its host-visible buffer of every
host-written table (a staging buffer or the table itself, as the next section
describes), and a submission fence. The first pass of frame *N* to record
submits the frame's upload into slot *N mod 2*, ahead of every view's
submission, which reads what it wrote. Before it rewrites a slot, an upload
waits on the previous upload's fence; that fence signals once every submission
queued before it has finished, so the views that read the slot two uploads
earlier are done with it. This is what lets a moving screen or a walking player
update its transform in place each frame without racing the GPU reading last
frame's copy. A rewrite of what every slot shares — a program
that outgrew its region, a new glyph atlas, a reloaded kernel — waits for the
whole device to go idle instead, because the submissions of other nodes read it
too. A grown mesh region and its previous-transform table do not: the buffers
they replace are kept until the upload after the growth completes, which one
queue signals only after every submission that could still read them.

### What a frame uploads

Writing host-visible memory costs CPU copies and memory bandwidth, which
matters most on unified-memory devices such as the Steam Deck. So a frame
writes only what changed since the frame before it.

Every table the kernels read from the host is a `GpuRegion`: the program
words, dynamic transforms, screen surfaces, screen
mappings, screen lights, bounded volumes, glyph decals and mesh draws, which the
residency's tables hold. What is not a table rides each pass's block instead:
the view's camera, far distance and debug view mode, the frame's shading levers
and its environment's rows, which every pass of a view writes into its pass
block (`SdfFrameBlock`) at the offsets the generated `sdf-world` interface
declares. A region keeps a host copy of its table, and a write owes only the
words that differ from that copy, one run for each stretch of changed words.
Where each region lives is the device's choice, made by `GpuResidency.Select`
from its memory profile and the table's size, with a reader always in flight:

- **Staged**, on a device the host cannot write in its own memory (a discrete
  adapter without an aperture): each ring slot has a staging buffer, and the
  `upload` pass copies the owed words into one device-local buffer the kernels
  read, one dispatch per region however scattered the changes are. The staging
  buffer states the copy: a 16-byte header, 8 bytes for each run, then the
  runs' words packed one after another, so it holds only what its slot owes and
  grows when a slot owes more. A region's host copy lives in native memory. A
  word nobody changed stays as an earlier frame left it, so a
  transform changed on frame *N* is still correct on frame *N+1*, even though
  that frame stages in the other slot's buffer.
- **Ring**, on a device with a host-visible aperture or unified memory: each
  ring slot has its own buffer the kernels read directly, and each receives
  the words it is behind by when its turn comes. Nothing is copied. On a
  discrete adapter the buffers live in its aperture, so the kernels read them
  from device memory; on unified memory they are the one pool.

Every pass of every view reads the tables through one descriptor set, the
`sdf.world` interface's World group at set 1: each ring slot's buffers, a
filler at the sampled values a bake job binds its own of, the glyph atlas and
the samplers. The tables own
one such set per ring slot; a frame binds the slot its upload wrote. A slot's
set is rewritten the first time a view binds it after what it binds moved (a
region grows, or the glyph atlas changes), without waiting
for the device: the upload that took the slot waited the fence that signals
after every view that bound the slot's set before.

Dynamic transforms are never compared as a table: the residency packs only the
rows the frame's moved set (`SdfFrame.MovedTransforms`) owes since the frame it
last consumed, through the serial captured when that frame received its moved
set. The region owes the words of those rows that changed. The
program is written only by a program upload, into a region sized to the live
program and grown by half again when a larger one arrives. A program built on
the thread pool carries the words it differs in from the one held before it
(`SdfFrame.ProgramDelta`), which its build measured, so tables holding that
program copy only those words (`GpuRegion.WriteRuns`) and compare nothing on the
frame thread; any other upload compares the program with the live one. Mesh draws
(`SdfFrame.MeshRows`, with the host's inputs still in `SdfFrame.MeshDraws`) occupy the residency's draw records,
one `SdfMeshRecord.DrawWords`-word record per draw, each naming a look entry of
`SdfMeshRecord.EntryWords` words in the residency's entry region, whose words
address each distinct mesh's geometry once in the presentation's mesh region
(`SdfMeshRegion`, [the decision](../../../decisions/rendering.md#a-draw-record-names-a-look-entry)).
`SdfMeshDresser` retains its owners' runs (a bake group's look entries and the pages its placements lie in, a copy's own
mesh's run), indexes binding dependencies by source slot or occurrence, and publishes
changed draw rows and changed entries through the rows' own journals (`SdfMeshRows.Changes`,
`SdfMeshRows.EntryChanges`), which the dressed frame reaches by reference; the frame's `MeshDrawChanges` stays the host's input.
The shared `GpuChangedRows` journal also backs `SdfMovedTransforms`. Frames publish only its
read-only `GpuRowChanges`; every consumer uses `GpuRowCursor` to collect its own skipped-frame
union at a captured endpoint. Reader, roster, revision or history refusal returns one
whole-table run. Runs can conservatively include unchanged gaps. A cursor commits after consumption.
Dense input journals also refuse a changed extent; the row table's stable-address journal
accepts extent changes and bounds the union to its captured endpoint. Each consumer retires a lost suffix.

A row table has private storage and one writer, returned only at creation. Its allocate,
free and set operations carry the journal, mesh claims, glass count and picking provenance.
Allocator tickets reject stale frees; occupancies never repeat within the table, including
across a start over. A reshaped group reallocates only its run. The arena names and unnames
changed rows through the same operations a full plan uses; moved meshes and their row chains
stage in one call. Producers
without a draw journal still supply a different list or move its revision, and the
tables compare that revised list. `SdfMeshDraw.SameStagedContent` supplies the one
exact comparison for both dressing and staging, including float bits and motion
interpretation. The row writer derives portal clipping from base draws through its own slot index,
which covers host, rigid-copy and in-place rows. Changed clips visit their old and new slot chains;
unchanged clips cost only ordered value comparison. Each clip owns a run of carried copies, and
changed membership is reconciled before publication. Ending a clip derives the base draw again,
including its authored clip plane and carry. `SdfSlotClip.Apply` remains the independent rebuild
oracle's clip step. `sdf.instances` reports written, clipped and restored rows by owner kind.
An empty draw delta still allows the GPU's final motion-history settle.

Only a start over rebuilds all owner runs: publication retry, free rows beyond
`SdfMeshRows.PackingFreeDivisor`, an operator pack, or restoring canonical order for
`SdfFrame.TickLocked`. Set operations retain the canonical flag; allocation and free clear it.
The first reconciliation and a completed start over set it. A canonical locked frame packs nothing.

Transform ownership cuts also reach mesh history independently of draw content.
A cut to a draw's root slot or a skin member actually named by a vertex starts a
new surface generation and seeds its current compact previous matrix. Equal pose
bytes do not suppress a cut. The mesh consumer collects only reseats through its
own captured endpoint; ordinary movement adds no cut-driven roster walk. Missing
history conservatively cuts dependent draws. Staged indices always equal producer indices.

`SdfWorldTables.StageMeshDraw` is the one record-writing door and `StageChangedEntries` the one
entry-writing door. A live row's record is observed and packed with its table identity and
occupancy and names its entry; a free row packs a record of zeros, which names no entry. An entry
whose mesh stands is packed at its arena placement with its generation; an owed or refused one is
packed absent, all zeros, which selection, the hit resolver and every other reader reject.
`GpuRowIndex` indexes each mesh's entries, so a landing revisits only those entries, and each
takes a new generation when it returns from absence. The doors also maintain the live glass row set.
Landing copies require the background recording's actual queue to be the device's frame queue;
row reuse relies on that queue's order.

The operator's `world.rows check on` compares every producer row against pure packing and every
entry against pure packing of its look, with independent generation ledgers for records
(occupancy, identity, slot, carry and clip) and entries (mesh, absence and occupancy), and pending
history seeds. It also compares the live dress as a multiset against the canonical rebuild, its
entries against the bake's looks. Background readbacks compare device records and entries to host
snapshots only when the region owes no copies or carry and no landing is in flight. `world.counters sdf.rows.check` reports comparisons, mismatches and
forcing counts; `world.rows status` names the first differing row and identity.
`world.rows force limit <bytes|auto>`, `force skip <tables|host|scene>`,
`force pack` and `force dress-fault [<dresses>]` exercise admission, expired history,
canonical packing and publication retry. `host.memory collect` and `gpu.faults lose` exercise trim and new tables.
The static scene's key is a per-row sum, and its diagnostic comparison is a multiset, so
packing rows alone keeps the trace scene. Its static-row set supplies scene-build snapshots.

The region starts with one draw record when the tables are built
and grows to the need plus an eighth when a list outgrows it. The mesh pass reads its triangles,
and the surface pass reads the winning draw's material.

Every staged copy records `region-copy.comp`, the one region-copy pipeline each
device has, which `Puck.Shaders` ships and every owner leases from the
pass-pipeline cache (`GpuRegionCopyPass`). An owner records a frame's owed copies through
`GpuRegionCopyRecording`: a barrier ordering the earlier reads of every staged
destination before the first copy, then the copies, then one transition per
copied buffer for its readers.

A still frame therefore writes no table. The sky and the bounded media animate
on the frame's presented tick (`SdfFrame.Clock`, the tick the state mirror
presented the frame's bound state at), reduced on the host so no pass reads a
clock: the twinkle's phase and the clouds' drift, which the World's environment
resolver integrates from each rate, keyed or literal, ride the pass blocks, which the
view's node writes whole each frame it renders, and each medium's advection and
pulse ride the volume table, which a frame writes only when the tick moves
them. `world.counters gpu` reports the tables' written bytes as
`uploads.host-visible` on its `upload` line.

Nothing on the live path waits for its own submission: the upload and each
view's passes are submitted and the fences do the pacing. A capture reads a
view back through the render graph, which serves it from a frame it renders.

A view's device-local scratch (the bake's instance masks and samples, the
cascade depths, visibility records, the mesh target) is *retained*: one allocation
per instance, shared by every frame slot rather than duplicated. The planner
orders each scratch resource's first use in a frame after the previous frame's
last use of it, which serializes that view's GPU frames against each other
while still overlapping CPU production with GPU execution. Only the view's
color output is kept per frame slot, so a consumer can read the previous
frame's image while the next one renders. A view holds no cascade: the world's
shadow layers are its residency's (`SdfWorldShadows`), one set per anchor, and
a view whose quality skips shadows (a portal window, a camera view,
`world.shadows off`) takes no anchor and its surface pass binds the tables'
filler in their place.

## Reading per-pass GPU cost

This section defines what each pass counts; the measurement procedure, and how
counts combine with elapsed time, is in [SDF performance](performance.md#the-measurement-loop).
The residency counts the work of its
upload's passes, and each view's node counts the work each of its passes
(`sdf.world$mask` through `sdf.world$composite`) records, with no arming and no
effect on the image: dispatches, indirect dispatches, barriers, pipeline and
descriptor-set binds, push-constant bytes, descriptor writes and host-visible
upload bytes. The upload's passes are `fillers`, the fillers' first
transitions and clears, which only the first upload runs; `upload`, the regions'
writes and copies; and `still`, `pose` and `shadows`. The separate
`sdf.environment` graph node counts its candidate, reduction, publication and
screen dispatches ([the environment map](#the-environment-map)), image
bindings, and kernel counter copies. Its named layer rows grow through the same
completed-slot retirement and memory accounting as other graph passes.
The `upload` pass follows each device's residency policy, so it is per-backend
deterministic, and `puck counters` does not hold the two backends to it.

Each view's passes also count their own work on the GPU: the march steps they
take, one for each field evaluation of a march or a query and for each sample of
a bounded volume, and the texels they write, one for each pixel whose output
they write (an image texel, or any word of a pixel's visibility record, so a
stage that returns before it stores counts nothing) and, in the mesh pass, one
for each fragment. The root graph's `place` passes, the overlay, the source
conversions and the post passes count the texels they write the same way. Each
wave sums its lanes' counts, a fragment stage's over the lanes that are not
helper lanes, and adds them with one atomic into the pass's row of the node's
kernel counters, which the node clears ahead of the view's first pass and
copies to the frame slot's readback behind its last; the counts join the pass's
line once the submission completes, as `march.steps`, `texels.written`, `shade.operations` and `environment.lookups`. The
bake samples in floats, so these counts are per backend deterministic. The clear, the copy and their
three barriers (after the clear, before the copy, and from the copy to the host)
count outside every pass. A pass the frame skips, such as a
cascade in a frame that draws no mesh, is reported as skipped, not as a
pass that ran and counted nothing. A view the cadence gate finds unchanged is not rendered at
all: the render graph keeps its latest output, and its passes record nothing.
Counts are published only once the GPU has finished the submission, so
`world.counters gpu` shows the newest completed frame.

In `Puck.World`, read the previous frame's passes with `world.counters gpu`;
[SDF performance](performance.md#the-measurement-loop) gives the procedure. The
counts are exact: the calls a pass records are the same on every backend for
the same inputs, and its march steps and texels written the same on every run
of one backend. `puck counters compare` holds a pinned workload's counts from
before a change to those from after it, pass by pass.

---

## Related resources

- The pass order and what each pass must respect when edited:
  [the rendering skill's kernel edit procedure](../../../../.claude/skills/rendering/SKILL.md#editing-kernels)
  and the fragment in
  [`src/Puck.Shaders.Model/Graph/SdfWorldPackage.cs`](../../../../src/Puck.Shaders.Model/Graph/SdfWorldPackage.cs).
- Measurement method and the register-pressure lesson:
  [SDF performance](performance.md).
- The two-deep upload ring and its per-slot fences: `FrameRingSize` in
  [`src/Puck.SdfVm/SdfWorldTables.cs`](../../../../src/Puck.SdfVm/SdfWorldTables.cs)
  and `SubmitUpload` in
  [`src/Puck.SdfVm/SdfWorldTables.Upload.cs`](../../../../src/Puck.SdfVm/SdfWorldTables.Upload.cs).
- How a view records its passes and binds the residency's tables:
  [`src/Puck.SdfVm/SdfWorldPasses.cs`](../../../../src/Puck.SdfVm/SdfWorldPasses.cs)
  and [`src/Puck.SdfVm/SdfWorldPassRecorder.cs`](../../../../src/Puck.SdfVm/SdfWorldPassRecorder.cs),
  [`src/Puck.SdfVm/SdfFrameBlock.cs`](../../../../src/Puck.SdfVm/SdfFrameBlock.cs), which writes each
  pass's block, and [the kernel interface declarations](../../../../src/Puck.SdfVm.Model/).

## Presentation picking

A rendered view exposes `SdfWorldPicker` through its `SdfWorldPasses`. A request
uses normalized view coordinates and reads one visibility pixel asynchronously.
The copy takes the record's first six words (24 bytes): the ray distance, the
identity, the material and the triangle, then the draw's frame slot and the
normal an inspector's request decodes. The identity supplies kind and source: the mesh draw
ordinal, which the host's pick map resolves to its placement. Every in-extent
record is the frame's own, so the answer needs no currency check. A queued
coordinate captures the program and immutable host identity map when its pixel
copy records, so a content revision before recording keeps the request. A view
change cancels it; after recording, a changed program or map rejects the answer
and the request records again. Pose-only mesh changes keep that map. The
identity's kind and source fields come from `SdfVisibility`, which the kernels
read through their generated spellings.

Build mode and locally opened passthrough panes demand hover from the same
picker. At most one copy is in flight: while it is, a moved pointer's latest
coordinate waits and records when the copy completes, so a moving pointer gets
an answer every round trip without forcing a render per frame. An answer for an
earlier coordinate is published with its own pixel (`SdfPickResult.X` and `Y`),
and the hover label (`WorldPickLabel`) names a placement only with the pixel it
was answered at. After an answer, continuing hover samples the next rendered
frame so geometry moving beneath a stationary pointer stays current. No demand
records no copy and forces no render. A one-shot request survives a reinstall of
the view's passes: a copy the retired recorder still held records again through
the one that replaces it. `world.view.pick <instance>
[<x> <y>]` exposes the same request/result seam to presentation automation.
`world.view.pointer <client-x> <client-y>` supplies an in-bounds console-only
presentation cursor override; `clear` restores the real pointer feed. It does
not move the OS cursor or send simulation input. The argument-free pointer
query keeps its existing readout.

