# The system map

Several of Puck's systems work out the same thing, each in its own way. The
owner's rule is that one mechanism answers each such question in its home and
every consumer reads that answer
([AGENTS.md](../../AGENTS.md#how-the-engine-is-built), "Systems that answer the
same question become one"). This page finds the places where two CPU-side
systems answer the same question and judges each from the code.

It covers the CPU side of the presentation and of the world's geometry:

- the field and program compiler;
- the bake's CPU stages, the mesh store and caches;
- residency and streaming, and the far tier's planning;
- mesh irradiance's CPU scheduling and settledness;
- contact, world fields and water, scatter and placement stamping;
- admission and estimates;
- disclosure and windows;
- measurement.

A GPU pass is named only where it reads a CPU-side answer. Simulation, state,
networking, hosting, the language and tooling are not covered here.

Each overlap gets one of three verdicts:

- **Agree:** the answers are the same, so one can be a merge candidate. A merge
  names the one home and what is deleted.
- **Disagree:** the answers differ where they should not. That is a defect,
  given with the case that fails.
- **Looks alike:** the systems answer different questions, so there is nothing
  to merge. The reason is given.

A claim cites the symbol it was read from. One that rests on inference says so,
and [what this map did not verify](#what-this-map-did-not-verify) lists those.

## Summary

Four open actions remain from the overlaps below (the field projection / lazy
GPU packing item and screen-binder bake readiness are already unified). The
remaining actions, in recommended order:

1. **Price a bake job by a fixed cost a dispatch plus the work its samples
   really walk.** The per-job log errs both ways: jobs of a few samples are
   priced near zero against a dispatch's floor, and large simple lattices are
   priced at the whole group's instructions while the walk skips most of them
   by bounds ([details](#the-bakes-price-and-what-the-gpu-measures)). This goes
   into the cold-bake leap's admission step.
2. **One viewer set for the lighting and scatter.** The lighting windows and
   scatter each find their own viewers, and both miss viewers the mesh demand
   counts:
   - The lighting's half is already favoured in streaming's decision 9.
   - A world drawn by a session's scene streams no scatter at all
     ([details](#what-is-near-the-viewer-and-at-what-detail)).
3. **Scatter's thinning agrees with the systems around it.** Today it
   disagrees with four ([details](#scatters-thinning)):
   - it reads the same rank as the placement's density, so distance erases
     the authored density pattern;
   - it ends at its own distance, which nothing ties to the stream radius;
   - a solid placement would collide with copies it hides;
   - the lighting and the shadows take its per-view cut as a change to the
     world.
4. **One labelled step derives every random value from its key.** Scatter,
   the standard's `scatterRandom` and the sampling types in `Puck.Maths` each
   spell it their own way ([details](#which-random-values-a-copy-draws)).

The [order](#the-order) places these against construction, the cold-bake leap,
the GPU frame leap and the sharing reshape. The [rejected merges](#rejected-merges)
list what looked like a duplicate and is not worth merging.

## The systems

### The field and program compiler

- **Reads:** what the scene emitters emit into an `SdfProgramBuilder`.
  `CreationStampEmitter` lowers creations, `WorldPlacementStamper` stamps
  placements, and screens, bodies and relief are emitted beside them.
- **Derives:** an `SdfProgram`. `SdfFieldGraph.Admit` builds a canonical
  schedule. `SdfProgram.Of` keeps a held program whose inputs match
  (`FieldInputsMatch`: the same canonical root `FieldKey`, appearance outline
  and bindings), and otherwise builds a new one. The constructor validates and
  analyzes the stream (Lipschitz clamps, instance bounds and capacity);
  `FieldWords` (bounds, skip spheres, `CompileRigidPlan`, part programs and
  side tables) and `ShadingWords` pack lazily on first GPU read.
  `SdfProgram.Project` builds an admitted-subtree `SdfFieldProjection` with
  explicit root modes and bindings without constructing another program.
- **Keeps it in:** the composition's program; the GPU tables' copy of its words
  (`SdfWorldTables`); a stage-scoped projected evaluator while a bake group
  runs `Bound` and `DecideMaterials` (released right after); and CPU-only
  programs on the authority (contact, placement ground) and in presentation
  (the query field) that never pack GPU words.
- **Answers:** the distance and material at a point, an enclosure of the field
  over a box, and whether two programs hold the same field.

### The bake's CPU stages

- **Reads:** the program, the residency's demand, the tier each group is
  granted, and the mesh library.
- **Derives:**
  - **Plan.** Bake groups (`SdfMeshBakeGroup.Plan`).
  - **Bounds.** Blocks of a lattice that an enclosure proves far from the
    surface, walked by a group's admitted-subtree projection
    (`SdfMeshPathBake.Classify` over `ProjectFieldEvaluator`, reused through
    `DecideMaterials` and released right after).
  - **Price.** Each lattice's price in GPU work (`TakeLimit.PerSample`).
  - **The memory door.** A group's sampling job takes a slot of the host
    memory account's authoring pool for its final lattice
    (`MemoryAccount.Owner.TryReserve`, with `HeavierWantsRoom` and `WantsRoom`
    deciding which residency gets the slot), and its finishing job takes one
    at the refinement queue's door (`TryReserve` with `finishing: true`). The
    pool is the one answer to how much room authoring has: the readback
    window, the store's sample reads and every bake share it, and the CLI's
    start admission leaves the same margin
    (`MemoryAccount.AuthoringMarginOf`) and reads the same held bytes
    (`HostMemory.HeldBytes`).
  - **After the GPU.** The contour and landing.
- **Keeps it in:** each group (`SdfMeshPathBake`'s group list), and the mesh
  store.
- **Answers:** what a group looks like at a tier; what a lattice costs; whether
  the bake still owes anything. One published sum (`PublishOwing`) is read
  through `Pending`, `DrawsPending` and `StillPending`, beside `DetailSettled`,
  `Filling` and `FarReadiness`. Current failures and refusals have their own
  product outcomes.

### The mesh store and caches

- **Reads:** a bake identity (`SdfMeshBakeClosure`) and a geometry key.
- **Derives:** nothing of its own. One key names a mesh at every level: on disk
  (`SdfMeshStore`), in the process (`SdfMeshLibrary` and its
  `SdfMeshBakeShare`), and on the device (`SdfMeshRegionStore`). A share stays
  claimed until its CPU and GPU work returns. Waiters contribute demand to
  the scene driving the attempt, and can start another attempt after retirement.
- **Answers:** whether this geometry was baked under this code before, and
  whether its words stand on the device (`SdfWorldTables.MeshResidencyPending`).

### Residency and streaming

- **Reads:** one immutable `SdfDisplayDemand` per captured scene. Its
  cameras are already mapped to the scene and carry their projected height.
- **Derives:** display priority and tier from one box reading
  (`SdfMeshDemand`). Each group retains a fixed-size motion bound, and the
  selector turns its measurements into a tier under the memory pools and one bias
  (`SdfResidencySelector`, `SdfResidencyGrant`).
- **Keeps it in:** the scene's `SdfWorldResidency`. The presenter routes
  seats, windows and full-scene skies with equivalent delivery to the same
  endpoint scene. The binder still checks each output's delivery proof.
- **Answers:** what is near a viewer, at what detail, and which visible glass
  should get a shading slot.

### Table lifetime and shader generations

- A table owns its glyph binding, named geometry and upload publication.
  Parking takes the tables out of service and the device retirement owns
  their bytes through the queue checkpoint.
- The device's presentation reload owner publishes validated kernel batches.
  A live scene follows those batches, and a parked scene reads the latest
  one before it builds its next tables. A bake whose kernel identity changed
  replans through the existing predecessor and placement doors.
- The pipeline catalog reserves authored specialization jobs before they
  start. The interpreter serves programs while they wait for a slot.

### The far tier's planning

- **Reads:** a frame of the world, and the options' far distance, never a
  viewer.
- **Derives:** a far product named by a digest of the world's plan
  (`SdfFarProduct.Take` and `Key`). On a miss it is derived from a residency
  that demands the groups it reads at their far tier
  (`SdfMeshPathBake.FarDemand` and `FarReadiness`). A complete CPU product can
  be collected while a view is still uploading other geometry. The binder decides whether
  a window draws its world whole, draws the product, or waits
  (`WorldScreenBinder.FarWindowOf`).
- **Keeps it in:** the mesh library's store. The binder keeps live claims
  only while a destination is wanted or a published output is still reading them.
- **Answers:** what a world looks like from far away, and when a window is far
  enough to show it.

### Mesh irradiance, on the CPU

- **Reads:** the shown views' cameras (`SdfMeshIrradiance.CaptureViewCameras`),
  the static draws, the lights and the budget's age bound.
- **Derives:**
  - **Windows.** A window of probes a level, kept about the first view's camera
    and its anchor (`WindowAnchor`, `WindowLow`).
  - **A trace scene.** The trace scene of the standing static draws, with
    floors where the judge admits them (`TraceDraws`).
  - **What changed.** A change hierarchy over the static draws that changed
    between two trace snapshots (`ChangedBoxes`).
  - **Settledness.** One test of being at rest, `AtRestUnder`, read by
    `Converged` and by `MeasurementPending`.
- **Keeps it in:** one volume a residency (`SdfWorldResidency.MeshIrradiance`).
- **Answers:** where light is owed, whether the volume is at rest, and what
  changed in what the light sees.

### Contact, and the presentation's query field

- **Reads:** solid placements and screens.
- **Derives:**
  - **The authority's contact field.** Its own fixed-point program
    (`WorldSolidField`), each solid copy emitted for contact with its margin
    (`CreationStampEmitter.EmitContact`).
  - **The analytic set.** Analytic colliders, with a field collider for a
    relieved creation (`WorldColliderSet`).
  - **Scatter contact.** Scatter cells as contact (`WorldScatterContact`).
  - **Navigation's rebake.** Navigation rebakes the box where two static
    contact fields differ (`IRegionalContactField.TryDifference`).
  - **The query field.** In presentation, a separate field for camera
    clearance, limb probes and picks (`WorldPresentationField`,
    `WorldQueryField`), stamped as the frame draws its static scene.
- **Keeps it in:** the authority's population, and each presentation and
  routed scene.
- **Answers:** what is solid at a point; what a camera or a foot meets.

### World fields and water

- **Reads:** the world's state lattices, stepped by reactions such as `Flow`
  over an authored bed row.
- **Derives:** on the authority, the next tick's rows. In presentation, a row
  with a height scale is drawn as a height field (`WorldFieldEmitter`,
  `SdfHeightField`): a reference mesh baked once and displaced by the current
  heights as it is drawn. Nets use the same displaced path
  (`SdfSheetDisplacement`).
- **Answers:** the water's height a cell, and the drawn surface of a height
  field.

### Scatter and placement stamping

- **Reads:** the definition's placements, the world seed and field rows.
- **Derives:**
  - **Placement.** Fixed-point occurrences of every placement
    (`WorldPlacementStamp.Resolve`). A row with a surface policy lands on a
    ground program compiled from its targets' contact shapes
    (`WorldPlacementStamp.GroundOf`), marched by
    `WorldSurfaceProjection`.
  - **Scatter.** Scatter cells are a pure function of the definition, the cell
    and the field values (`WorldScatterGenerator`). They are kept once in the
    process for the authority and every presentation (`WorldScatterStore`), and
    streamed around viewers (`WorldScatterView`). Each copy's variant, scale,
    tilt and yaw are drawn from its id unless the placement's program writes
    them (`WorldScatterGenerator.TryBuild`).
  - **Thinning.** Each presentation drops copies by their distance to its
    nearest view (`WorldScatterView.KeptByThinning`). It keeps every copy
    within `thinFrom` and none beyond `thinTo`; between them, a copy stays while
    its rank is below the share of the band still ahead of it.
- **Answers:** where every copy stands, the same on the authority and in
  presentation, and what ground lies under a candidate.

### Admission and estimates

- **Reads:** each client's next job and its price, the frame's GPU time and the
  display's period.
- **Derives:** a frame allowance the background jobs must fit
  (`SdfGpuWorkBudget`). Turns are weighed by each residency's share of the
  display's pixels (`SdfGpuWorkBudget.WeightOf`). A learned time per unit comes
  from each kind's timestamps (`SdfGpuWorkRate`); the bake's rate is a fit over
  several features (`RobustDecayedRegression`), the other kinds' a line.
- **Answers:** what a job will cost, and whether it fits before the next frame.

### Disclosure and windows

- **Reads:** the policy, each session's admission, and what its stream
  delivered.
- **Derives:** which sessions share a disclosure class (`WorldDisclosureClass`).
  It also decides which residency draws each window, routed scene and infinity
  layer (`WorldScreenBinder`).
- **Answers:** what a viewer may be shown. The two defects the owner's ruling
  fixes first live here
  ([the ruling](disclosure/frame-provenance.md#the-owners-ruling)); this map
  found no other overlap in it.

### Measurement

- **Reads:** the screen binder's bake and residency readiness, shader status,
  each residency's lighting, and the GPU clock.
- **Derives:** the reasons a World is not at rest, by kind
  (`WorldMeasurementState.Reasons`), which the benchmark stamps at each
  chapter's opening and close (`WorldBenchmarkCommandModule`).
- **Answers:** whether a reading may be taken.

### Authored paths

This one crosses into simulation, listed because presentation and simulation
both read it.

- **Reads:** a world's `curves` rows, in their `knots` or `points` form
  (`WorldCurveRow`).
- **Derives:** one compiled form per row, three-dimensional cubic-Bézier
  segments in fixed point with an arc-length table
  (`CompiledCurvatureSpline`), and one sampler over it
  (`CompiledCurvatureSpline.EvaluateRaw`).
- **Answers:** where a path is, and which way it runs, at a distance along it.
  `curves` is the one curve system: camera rails (the camera program's `path`
  op), producer routes (the `curve` target), rig waves (`curve:<row>`) and rule
  reads (`curvePoint`, `curveDirection`, `curveLength`) all read this answer,
  and none derives a curve of its own.

## The questions

### What changed

[The change record](change-record.md) is the design: one record at two
granularities, rows and boxes, each written at one door, with what each system
below became.

| Who answers | How |
|---|---|
| The scene emitters | A change list for copies and a row journal for draws (`MeshInstanceChanges`, `MeshDrawChanges`), both on the row record (`GpuChangedRows`); their revisions say a program must be composed again |
| `SdfMovedTransforms` | The transform slots each frame rewrote, on the row record |
| `SdfWorldTables.NoteMotion` | The box record's selection view: each staged change with its box before and after, read by the motion scopes and the near, far and secondary cascades |
| `SdfWorldShadows.CasterChanged` | The box record's caster view: each static caster change, named once at the same staging with its boxes, read by the distant map, which redraws its rectangles |
| `SdfMeshIrradiance.ChangedBoxes` | The trace scene's static draws compared before and after, as multisets of mesh, transform and material |
| `SdfProgram.Of`, `SharesField` | Whether a new program holds the same field |
| `WorldDocumentInputs` | Which parts of a document a product read, and which an edit changed |
| `IRegionalContactField.TryDifference` | The box where two contact fields differ, on the authority |

**Static draws: one door, two views; the light apart.** The staging names
each change once and each reader takes the view it shows:

- **The selection view** (`NoteMotion`) reports every staged row, so the
  cascades see a tier swap.
- **The caster view** (`CasterChanged`) reports only a caster change
  (`SdfMeshDraw.SameCaster`), leaving out a tier swap the view or the memory
  budget makes and an eviction, because the distant shadow map draws casters
  coarser than a tier's step. It replaced a counter that redrew the whole map.
- **`ChangedBoxes`** compares what the light traced (`TraceDraws`), which holds
  a group's floor where the floor stands and leaves out meshes whose words do
  not stand. That set is not the staged casters, so the light stays apart until
  its trace scene is built incrementally
  ([change record](change-record.md#steps), step 1).

**The same field: agree, already one door.** `SdfProgram.Of` is where a
program is kept or replaced. After it, `SharesField` (the same storage) is what
the bake's `Adopt` and the far product's `Take` read. The tables' program upload
also compares the words (`FieldWords.SequenceEqual`) when the storage differs.
That answers another question, whether the device needs new words for a
program built again with equal content.

**An edit's reach: looks alike.** Navigation's `TryDifference` runs on the
authority in fixed point; presentation's readers run on what was delivered.
They are different trust domains and stay apart. Construction asks what an
edit reaches beyond its pages
([construction](construction.md#what-is-not-yet-known)). What both sides can
share is one pure function from a delivered edit to its padded box, each side
calling it on its own data.

**Document parts: agree, already one mechanism.** Products record the parts
they read and an edit names the parts it changed, in one vocabulary
(`WorldDocumentInputs`).

### What is near the viewer, and at what detail

| Who answers | Which views count | Measure |
|---|---|---|
| Mesh tiers, bake order and screen slots (`SdfMeshDemand`) | Mapped observers from `SdfDisplayDemand` | Projected density and widened frustum |
| Lighting windows (`CaptureViewCameras`) | Shown views of this frame; the first leads | A fixed spacing a level |
| Scatter (`WorldScatterView.NoteViewers`) | The boot presentation's frame views, up to `PlayerRoster.MaxSlots` | Distance |
| Body update rates (`WorldCreationInstances.RateBy`) | Every view, detail zero when not shown | `DetailHeight` |
| Exposure and the camera sample (`SdfViewExposures`, `SdfMeshIrradiance.CameraSample.cs`) | Shown views | None |
| The far window switch (`FarWindowOf`) | Each window | The glass's whole span (`GlassSpanOf`), with hysteresis |
| Background weights (`SdfWorldResidency.EndPack`) | The frame | Its share of the display's pixels |

**The lighting windows and the demand: disagree. Already tracked.** The windows
read only the shown views of their own frame (`CaptureViewCameras`). They
ignore `AnticipatedViews`, and the finest window anchors on the first view
(`WindowAnchor` reads `m_viewCameras[0]`). The failing cases, inferred from the
code:

- **A camera easing toward another wall.** The meshes there are demanded
  before the camera arrives. The light's window moves only once it is there,
  so the place first shows the camera sample's stand-in.
- **A split screen.** The second seat's finest probes are what fits around the
  first.

Streaming's decision 9 already favours the lighting reading the demand's
points instead of deriving its own
([decision 9](streaming-and-memory.md#decision-9-lighting-reads-the-same-demand-and-pays-on-demand)).

- **Home:** `SdfMeshDemand`.
- **Deleted:** the view walk in `CaptureViewCameras`.

**Scatter and the demand: disagree.** Scatter streams around the positions the
boot presentation records (`WorldFramePresenter` calls `NoteScatterViewers`).
`UpdateScatter` is called only from `WorldSceneEmitter.PrepareFrame`.
`WorldSessionSceneEmitter` holds rigid assets (`m_pool.Rigid`) but never
streams scatter, and nothing records where views are heading. The failing case:
a world drawn by a session's scene (a window or a session screen onto another
world) draws its meshes and none of its scatter. That is read from the code;
how it looks, and whether it was meant, is unverified.

- **Home:** the residency's demand points, read by whichever emitter draws the
  world.
- **Deleted:** the presenter's own position list.

**The demand's solid cores and the lighting's occluders: different answers,
kept apart.** The demand refuses a group that a body's certified core hides
from every demand point (`SdfSolidCore`, carried on the instance and collected
by `SdfMeshDemand.Hide`): a sphere proved inside the solid, so a refusal never
drops a surface a view can see. The lighting's occluder (`SdfOccluder`, fitted
by `WorldCreationOccluders`) is a stand-in for a creation's mass, fitted to its
bounds, and may reach outside the solid, which a soft shadow tolerates and a
refusal cannot. A body with a core could offer it to the lighting as its
occluder (a moon's shadow on its planet); nothing reads it that way yet.

**The far window switch and the demand: agree, already one door.** Both
measure a fitted window by `WindowDemandOf` (`WorldWindowFrustumFit.ShownHeight`).
The switch measures the whole glass rather than the part in view, so turning
away from a door does not switch it. That is its own documented choice.

**Body rates, exposure and the camera sample: agree, already one definition.**
Each reads `SdfViewSnapshot.HasDisplayDemand` and `DetailHeight`, defined once
on the view.

**The two display shares: looks alike.** The graph host measures each view's
share of the display's height (`DisplayShareOf`, which picks a nested view's
quality row) and of its pixels (`DisplayAreaOf`, which weighs its background
work). They are different questions from one source. The names mislead, though:
`WorldRenderSettings.DisplayShare` is the height share, while
`SdfFrame.DisplayShare` is the pixel share.

**The bake's weight and the GPU turns: agree, already one input.**
`SdfWorldResidency.EndPack` sets both from the frame's pixel share, through
one clamp (`SdfGpuWorkBudget.WeightOf`). They order different resources: the
bake's workers and memory room, and the GPU's time. The owner's rule keeps
systems that only compete for a resource apart.

#### Scatter's thinning

Thinning is scatter's answer to "at what detail": a share of the copies, by
distance. Four other systems answer part of the same question, and it
disagrees with each.

**What thinning keeps of the authored density: disagree.** The generator keeps
a copy while its rank is below the density the placement's program writes
there (`WorldScatterGenerator.TryBuild` drops it when
`rank >= result.Density`).
Thinning keeps a copy while the same rank is below 1 − t, where t is how far
through the band the copy stands (`KeptByThinning`). Two limits on one rank
make the shown density min(d, 1 − t), where d × (1 − t) was meant:

- A sparse region keeps every copy until late in the band, then loses them
  all over a short distance. A dense region thins from `thinFrom`.
- Once 1 − t falls to a region's density, that region shows the same density
  as every denser one, so the authored pattern is gone.

The failing case is in the highland lab (`worlds/debug/labs/highland.puck`).
Its tall grass thins from 26 m to 52 m, and its program scales density by the
moisture field. Where the program writes 0.3, no copy thins before 44.2 m, and
beyond that the dry and the wet ground show the same density. This is a cause of the
coverage loss the open item on detail that conserves what it replaces names
([wave](wave.md#items)).

- **Fix:** thinning keeps a share of what the density kept. The copy carries
  the density it was kept at, and thinning compares rank ÷ density with 1 − t.
- **Deleted:** thinning's reading of the raw rank.

**Where scatter ends: disagree.** Two authored distances answer it, and nothing
ties them:

- Streaming generates and holds each cell whose box lies within `streamRadius`
  of the box of the cell a view stands in (`WorldScatterView.Stream`).
- Thinning drops every copy beyond `thinTo` of the nearest view.

The validator checks only that 0 ≤ `thinFrom` < `thinTo`
(`WorldDefinitionValidator.Placements`). The failing cases:

- **`thinTo` beyond `streamRadius`.** The band is cut where the streamed cells
  end. That edge follows the cells, and the copies at it still stand at a
  share of 1 − t. No live document writes this, and the validator accepts it.
- **`thinTo` inside the streamed cells.** The outer cells are generated, with
  each candidate projected onto the ground and run through the program, for
  copies that are all dropped. The highland lab's tall grass streams every
  12 m cell whose box lies within 52 m of the box of the view's cell, so cells
  reach past 60 m, and thinning keeps no copy beyond 52 m.

One reach answers both:

- **Home:** a placement with a band streams the cells that can hold a copy
  within `thinTo`. That is the stream test, with `thinTo` as its radius.
- **Deleted:** `streamRadius` as a second number on a placement with a band.

**What stands where thinning dropped a copy: disagree, not yet reached.**
Contact on the authority takes every generated copy of a solid scatter
placement: `WorldScatterContact` reads the shared `WorldScatterStore` and has
no rank test. Each presentation draws only what thinning keeps. A solid
placement with a band would collide with copies no view draws. A body standing
beyond `thinFrom` of every view, such as an inhabitant seen from a distance,
would stop against a copy that is not shown. No live document has one: the
lab's thinned tufts are not solid, and its solid rocks have no band. The
validator allows the combination.

- **Fix:** what collides is drawn. A view does not thin a placement whose
  copies collide.

**Thinning taken as a change to the world: disagree.** Thinned copies are drawn
as static: `WorldScatterView.LayOut` makes them with `isDynamic: false`, so
`SdfMeshDraw.IsStatic` holds. Thinning lays the copies out again whenever a
view moves more than half a metre (`ThinningStep`, `ThinningMoved`), adding and
dropping the copies whose rank the new distance crosses. Each such copy
reaches two readers:

- The lighting relights the box of each static draw added or dropped
  (`SdfMeshIrradiance.ChangedBoxes`).
- Each is a static caster change (`SdfWorldShadows.CasterChanged`), so the
  distant shadow map draws its rectangle again.

So walking through a placement with a band relights probes and redraws
rectangles of the distant shadows for copies whose world did not change. The
cost is not measured.

- **Home:** the lighting and the shadows read what the world holds, the
  streamed copies. Thinning cuts only what a view draws. Whether that cut is
  made on the CPU or in the views pass's culling is for the open item's
  design section.
- **Deleted:** the re-layout's changes to static draws.

**Beyond the stream radius: no system answers.** The far product leaves
incidental draws out (`SdfFarProduct.Take`), and every scatter copy is
incidental (`WorldScatterView.LayOut` sets `Incidental`). So nothing shows a
placement's scatter beyond the cells it streams. That is a gap, which the open
item's aggregate rung fills, and not two answers that differ.

### What this surface is

**Ground that is a height function: no system answers it.** This is a missing
answer, not a duplicate. The bake contours every surface from a 3D lattice.
Height fields and nets are 2D displacements because of their type, never
because a field was found to be one. Construction's open question owns this,
with its first reading of what the moon's ground costs
([construction](construction.md#what-is-not-yet-known)). When it is built, the
answer comes from the field (a bound on its gradient), and the existing
displacement path draws it.

**The contact-style programs: looks alike.** Each is compiled from a different
subset for a different reader. All of them share the emitters.

| Program | What it emits |
|---|---|
| The authority's contact field (`WorldSolidField`) | Solid placements with their margin and field-backed jitter fields, screens widened by the margin, gated solids included; scatter, dealt templates and moving rows left out |
| The placement ground (`WorldPlacementStamp.GroundOf`) | The contact shapes of one row's targets, with their margin |
| The query field (`WorldPresentationField.BuildParts`) | What the frame draws (`WorldPlacementStamper.EmitStatic`), ungated solids only, screens without door glass, no margin |
| Relief colliders (`WorldColliderSet`) | One relieved creation's own field |

A camera stops at what is drawn and a body at contact shapes, so neither field
can stand in for the other.

**The water's bed and the drawn ground: looks alike.** The bed is an authored
lattice row in simulation, and the drawn ground is presentation. Whether
digging moves the bed is construction's question of what an edit reaches.

### What work costs

#### The bake's price and what the GPU measures

**Verdict: disagree, but not as first inferred.** The take prices a lattice
per sample as `SampleSetupWork` plus the group's instruction count
(`SdfMeshPathBake.BakePrice.Of`, with `SdfMeshBakeGroup.FieldInstructions`),
and a mean-following rate (`SdfGpuWorkRate`) turns those units into seconds
from the jobs' timestamps. Reading the code settles what the 5,600× is and is
not:

- **It is one job.** The figure is `max-actual/estimate` in
  `SdfGpuWork.ClientUnits.DescribeEstimateError`: the largest ratio of measured
  to estimated seconds over every measured job of the bake, the first jobs
  included, which are estimated from the rate's prior before any timestamp has
  taught it. It says nothing about the typical job.
- **It is an underestimate, which the static count cannot cause.** The GPU walk
  never runs more instructions than the count: `mapCore` (`sdf-map.hlsli`)
  walks the world segments and only the lattice's visible instances, skips
  whole unions by their bounding spheres, and collapses rigid chains into
  leaves, so the count can only overprice a sample.
- **The per-job log shows the error runs both ways.** On the Steam Machine's
  cold bake of the official world, the ratio of measured to estimated GPU time
  over 1,282 jobs reads p50 0.73, p90 1.89, p99 10.3 and max 2,938. The worst
  underestimates are jobs of five or six samples priced at about zero against a
  measured floor near 0.06 ms: the price carries no fixed cost a dispatch. The
  worst overestimates are lattices of tens of thousands of samples over simple
  shapes (a limited repeat of boxes, transformed spheres), priced 1,000 to
  5,000 times their measured time: every sample is priced at the group's whole
  instruction count while the walk's bounding-sphere skips and visible-instance
  masks run a small part of it. Noise instructions are not among the worst
  five, so unequal instruction costs are not the leading cause.
- **The cause is generic, not the bake's.** The probe estimates (235×) and the
  upload estimates (154×) have no instruction count and show the same kind of
  error.

- **Home:** the one multivariate cost estimator. `RobustDecayedRegression` in
  `Puck.Maths` is a decayed, Huber-weighted, nonnegative least-squares fit with
  a prior; `SdfGpuWorkRate` fits the bake on it with three features: one a
  dispatch, the lattices' taps, and their taps times the instructions each
  lattice's instance mask leaves (`SdfMeshBakeGroup.FieldInstructions`, now the
  mask's selection rather than the group's whole count). The fitted cost a tap
  becomes the price's setup (`BakePrice.Setup`), and the samples persist in the
  mesh store as a warm prior for the next run, keyed by the bake kernel.
  Replayed offline over the Steam Machine's run above (whose log has no masked
  count, so the whole count stands in for it), the miss factor (the larger of
  measured over estimate and its inverse) falls from p50 1.86, p90 9.3, p99 52
  and max 5,234 to 1.44, 4.6, 40 and 476, and the fixed cost it learns, about
  0.076 ms a dispatch, is the measured floor of the jobs priced at about zero
  (0.062 to 0.067 ms). The bake report ranks the worst jobs by that factor,
  marks each over or under, and counts jobs estimated under a microsecond apart
  with their measured floor. Per-opcode weights come after, only if the
  remaining error needs them; probes, uploads and host admission move onto the
  fit next.

**The memory door and the GPU budget: looks alike.** One admits a lattice into
host memory, and the other admits a job into the frame's GPU time. The owner's
rule keeps them apart.

### Whether something is settled or current

#### Bake readiness in the screen binder

`SdfResidencyReadiness` names the current bake, static geometry, table and
kernel milestones. The bake wait uses the bake outcome through
`WorldScreenBinder.FirstPending`. The residency wait also needs completed row
publication from each contributing table. A parked view can contribute its
retained image until a reader asks it to wake.

**Measurement and the binder: agree, already composed.**
`WorldMeasurementState.Reasons` reads the binder's `PendingBakeSummary` and
`PendingMeshResidencyReason`, and adds shader status, each driven residency's
lighting and the clock. The benchmark stamps the same answer.

**The lighting's settledness: agree, already one door.** The iteration clock's
lit stage reads `SdfMeshIrradiance.Converged`, and measurement reads
`MeasurementPending`. Both go through `AtRestUnder`; measurement also waits for
the history fill while nothing moves. `Settling` is a different question, whether
any work is in flight now (`SdfWorldResidency.OwesPreparation`, a frame's
`LightingPending`).

**The bake wait and the lighting: looks alike, with a tracked gap.**
`world.wait bakes` reads bakes only, and measurement reads lighting too. Step 9
of streaming already records that the wait returns before the trace scene has
rebuilt over swapped meshes
([step 9](streaming-and-memory.md#step-9-lighting-on-the-same-demand)).

Device readiness follows each table's geometry words, row changes and the
upload that published them (`SdfWorldTables.MeshReadiness`). Far derivation
reads CPU readiness, while a visual replacement keeps its predecessor until
every piece can draw in the device region.

### Which copy of the field a reader walks

**Verdict: looks alike as readers; bake CPU stages read a projection.** The GPU
bake walks the one packed program through a selection per lattice. The bake's
CPU stages read an admitted-subtree projection (`SdfFieldProjection`, with
`SdfFieldRootMode.IncludeDetail | SdfFieldRootMode.Unculled`):

- `SdfProgram.Project` projects a group's instructions, slot poses, sampled
  snapshots, decoded relief masks and immutable side-table references in one
  pass without constructing another `SdfProgram` or retaining the parent program
  ([the graph](field-programs/research-graph.md)).
- `SdfFieldEvaluator` compiles both `SdfProgram` and `SdfFieldProjection`
  through one `ISdfFieldSource` path, using `PartitionPoint.Of` for side-table
  lookups.
- `SdfMeshPathBake` holds a group's compiled projected evaluator only across
  `Bound` and `DecideMaterials`, releasing it immediately after
  `DecideMaterials` in `Split` (and on empty bounds, `EndEmptyFinal` and
  `Group.TryRelease`).

**Lazy GPU packing.** Code inspection confirmed that no production CPU reader
depends on the side-table `Data0.X` offsets packing writes for
`SdfShapeType.ConvexPolygon`, `SdfShapeType.Sweep` or `SdfShapeType.Path`
(`SdfFieldEvaluator` reads host side-table arrays by instruction index;
`SdfMeshGeometry` and `CompilePartPrograms` clear `Data0.X`; only
`AnalyzeLipschitz`'s `SdfOp.PopField` `Data1.Y` scale is read on the CPU and
stays eager). `FieldStorage.EnsurePacked` and `SdfProgram.AppearanceSection`
pack `FieldWords` (including `AnalyzeBounds`, `CompileRigidPlan`,
`CompilePartPrograms` and side tables) and `ShadingWords` at most once on first
GPU read via `Volatile.Read` + `LazyInitializer.EnsureInitialized`, writing
side-table offsets directly into the local word buffer so `InstructionRows`
stays immutable for concurrent CPU readers. `WorldSolidField.BakeHash` folds
`program.FieldKey` instead of reading `FieldWords`, so authority contact
fields, placement ground, presentation query fields, relief colliders and
scatter contact never pack GPU words.

### Which random values a copy draws

| Who answers | How |
|---|---|
| The scatter generator's own draws (`WorldScatterGenerator.TryBuild`) | Five for each copy (variant, scale, tilt, tilt direction, yaw), each `Pcg3dLatticeNoise.Hash01` of the copy's mixed id, with the placement's seed XORed with its own constant, `0x11111111` to `0x55555555` |
| The standard's `scatterRandom(stream)` (`worlds/standard/scatter.puck`) | The program's `hash` (`Pcg3dLatticeNoise.Pcg3d`) of the same id and seed, with the stream's float bits XORed into the first word |
| The placement's salt (`WorldScatterGenerator.Compile`) | `ProbeHash` of the world seed, the placement's id and its authored seed |
| The sampling types in `Puck.Maths` | Each its own constants: `NoiseSeedStreamY`, `NoiseSeedStreamZ` and `HashTumble` (`Pcg3dLatticeNoise`, public because the GPU's hash is generated from them), the edge and face streams (`ProgressiveBlueNoise`), `ScrambleSeparation` and `StreamStride` (`DigitalNetSampler`) |

A search outside `Puck.Maths` for the golden-ratio and Murmur constants also
found the presentation's form pieces, which add the piece's index times the
golden ratio to a seed (`WorldFormPieces`), and, in simulation and outside this
map, `FixedFlockSteering.IndexPhase`.

**Verdict: agree; a merge candidate, already an open item.** Each of these
separates the consumers of one key by mixing a label into the key before a
hash, and `Puck.Maths` has no step for that:

- Its only public forms serve the digital nets:
  `DigitalNetSampler.DeriveKey(x, y, stream)` takes only a 16-bit site, and
  `DeriveScramble` separates two coordinates by one fixed constant.
- The sampling wing's rule of one stream per system, with small consecutive
  ids, is for the sequential `Pcg32XshRr`, which keeps state. A copy's draws
  must keep none.
- The placement's salt borrows `ProbeHash`, the determinism probe. Its hashing
  rule names one algorithm for each purpose, and deriving a seed is not among
  them.

Nothing disagrees today. Within a placement, the generator's constants go into
the hash's third word and none is zero. The program's streams go into the
first word and leave the third as the seed. So no authored draw repeats the
input of one of the generator's draws. The cost is several spellings of one
step, and the next consumer inventing another.

- **Home:** one labelled derive step in the sampling wing of `Puck.Maths`,
  beside `InvertibleBitMix`, with its law. The generator, the placement's salt
  and the wing's own types take their labels from it. `scatterRandom` reaches
  it through a program op, which is the language's to add.
- **Deleted:**
  - the five constants in `TryBuild`, and the wing's own stream constants;
  - the second fold of the authored seed: the placement's `Seed` XORs the
    authored seed in again after `ProbeHash` has taken it;
  - `NoiseSeedStreamZ`, which differs from `HashStreamB` only in its low byte.
    Its comment keeps it because baked fields were hashed under it, but a
    baked field is a cache, so that is no reason to keep it.

The open item names the same step, with its generated HLSL twin
([wave](wave.md#items), "Labelled seed derivation"). Its HLSL sites are outside
this map.

## The order

- **Construction** reads edits through [the change record](change-record.md)'s
  doors. From this map it takes the edit's padded box as one function both
  sides call, built with that function's second reader, and ground as a height
  function remains its own open question.
- **The cold-bake leap** takes action 1 of the summary first, as its admission
  and estimates step, with field projections and lazy GPU packing already in
  place before the per-axis splits and the sparse slot index
  ([field programs](field-programs.md)).
- **The GPU frame leap** is outside this map. Nothing here blocks it.
- **The sharing reshape** comes after action 2. Sharing compiled programs by
  digest builds on lazy GPU packing: a reader that never uploads holds no
  packed copy. A lighting volume shared by content key must follow every
  residency's viewers, which only the demand holds.
- **Action 3** goes into the design section the open item on detail that
  conserves what it replaces asks for, before that item lands with
  visibility's V2a. Once thinning is gated by projected pixels, where the
  copies end depends on the view, so the stream reach has to be derived from
  the band rather than written beside it. The scatter half of action 2 touches
  the same file and can land with it.
- **Action 4** needs nothing first. It moves every scatter copy and changes its
  variant, scale, tilt and yaw, and it changes the noise that baked fields and
  field lattices read. The replay hashes of the worlds that read these are
  recorded again. State kept by a copy's id, such as a harvest, then marks
  another copy; deployed data is scratch, so it is reset with the change.

## Rejected merges

- **The light's trace on the staged casters.** The trace scene holds floors and
  leaves out meshes whose words do not stand, so its changes are not the staged
  casters' ([what changed](#what-changed)).
- **One contact program.** Each subset serves its reader, and the authority's
  programs are fixed-point state that presentation never feeds.
- **Line of sight on the analytic colliders.** A world that needs line of sight
  but not field contact compiles the solid field for sight alone
  (`WorldDocument.RequiresSolidField`, `WorldPopulation`'s target field).
  Whether the analytic set can answer a segment was not checked, so this is not
  proposed.
- **One scheduler for memory and GPU time.** These resources only compete, and
  the owner's rule keeps them apart.
- **The far product's plan from the bake's.** `SdfFarProduct.Take` plans the
  groups again at the options' far distance. It must name a product from a
  frame alone, with no bake, and it plans once per naming.
- **Authority interest with residency demand.** The authority decides what a
  session may receive. Letting a client's view drive that would let it shape
  its own disclosure.
- **The water's bed from the drawn ground,** and **height fields into the
  bake's lattice.** The first crosses the determinism boundary. The second
  undoes the reason a height field exists, which is that a moving height keys
  no new mesh.

## What this map did not verify

Each item is a request to the lead.

- **The fitted bake price on a cold bake.** Run 1's replay above lacks the
  masked count; a cold bake with it judges the fit by the bench's estimate
  percentiles, admission wait and refusals
  ([the bake's price](#the-bakes-price-and-what-the-gpu-measures)).
- **Peak cold-bake memory after lazy packing and field projections.** Run a
  cold bake of the fresh debug world (`bench startup --bake`) with `host.memory
  names` at peak to measure what remains of the `SdfInstruction[]` and
  `RigidLeafPlan[]` churn (the bake-census reading found them to be
  program-build churn rather than held group copies).
- **Whether a world drawn by a session's scene shows no scatter, and whether
  that was meant.** Look through a window onto a world with scatter, from the
  integration tip.
- **Whether the lighting's stand-in shows on a camera ease.** On the gallery
  route, count frames lit by the camera sample and frames owing first light
  across its cuts.
- **The probe and upload estimate errors** (235× and 154×).
- **How the density pattern looks with the band.** The arithmetic is read from
  the code. In the highland lab, from the `hollow` spawn, compare the tall grass
  across the moisture gradient with and without `thinFrom` and `thinTo`.
- **What thinning costs the lighting and the shadows.** Walk the highland lab's
  sward along one path with and without the band, and count the boxes the
  lighting relights and the distant shadow map's redraws.
- **Whether one dropped copy restages every later copy.** The scatter's pool is
  filled in order (`m_pool[used]` in `WorldScatterView.LayOut`), so dropping a
  copy moves each later copy into the slot before it. Whether the tables then
  restage each moved row was not read.

---

[Plans](README.md) · [Change record](change-record.md) · [Construction](construction.md) · [Field programs](field-programs.md) · [Streaming and memory](streaming-and-memory.md) · [Frame provenance](disclosure/frame-provenance.md)
