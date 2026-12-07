# Probe lighting: one scheduler, one publication door, one readiness

The probe lighting system (`SdfMeshIrradiance`, its partial files and
`SdfMeshProbeGpuWork`) is the mesh path's indirect light. It hit a hard wall:
about 130 commits to one file in three weeks, and an independent audit found its
mechanisms overriding each other. This plan replaces the parts that fight. It
keeps the parts the audit found sound.

The plan is a design first and a build after it. Each step below names what it
deletes and the check that closes it.

## What stays

These parts answer their questions once and correctly. The replacement keeps
them as they are:

- **The trace scene and its traversal.** `SdfMeshIrradianceScene` builds the
  static triangles' hierarchy. `Intersect` and `Unblocked` share one walk, which
  the device's software and ray-query stages mirror.
- **Placement and coverage.** `PlaceBatch` moves a probe's origin off geometry.
  `Select`, `Gather` and `sdfMeshProbesAt` choose and weigh the probes a
  receiver reads, sheet-aware and signed.
- **The relight kernels and the record format.** The cubes, the fixed hits, the
  jittered correction, the light lists and the masks, as
  `sdf-probe-relight-stage.hlsli` and `SdfMeshIrradianceProbe` define them.
- **Withdrawal and eras.** `SettleLight`, `Withdraw` and `StartEra` keep a cut
  synchronous to the frame and keep epoch comparisons exact.
- **The toroidal windows** (`WindowLow`), the camera and medium sample, the CPU
  reference and the bounded readback.

What is replaced is the layer in between: how work is chosen and priced, how a
finished job becomes the published record, and how the volume says whether it is
ready.

## The inventory

Each mechanism, the question it answers, and whether it fights another.

| Mechanism | Question | Fights |
|---|---|---|
| Listing (`List`, `ListGpu`) | Which cells owe work, in what order? | Yes: the GPU listing calls a cell a trace before it knows, and the pricing pays for that guess |
| Credits (`Grant`, `WorkList`) | How much work may run this frame? | Yes: trace credits pay for relights `SelectBatch` makes of them |
| Device selection (`SelectBatch`) | Do a moved scene's changes reach this probe's hits? | Yes, with the credits (above) |
| Hit ownership (`m_hitOwners`, `AdoptGpuHits`) | Which hit slot holds a cell's fixed hits? | Yes: `BeginRelightGpu` adopts a trace's slot and frees the old one before the snapshot check |
| Acceptance (`Accept`) | Which results become the volume's record? | No: one door, which decides before anything is shown ([one publication door](#one-publication-door)) |
| Device publication (`RecordPublish`) | Write the accepted records, lists and history where readers find them | No: it copies only what acceptance decided |
| Settledness (`Measure`, `m_behind`, `m_cycleStart`, `AtRestUnder`) | Is the light within its age bound? | Yes: the verdict is taken at listing and stands until the next listing, while the probes it judged age or land |
| Geometry debt age (`m_geometryClearAt`) | How old is the geometry work owed? | Rot: it measures a busy interval, not the oldest debt |
| `Converged` and `MeasurementPending` | Is the volume lit for the edit clock, and settled for a reading? | Two goals that call themselves one answer |
| Scene identity (`StaticKey`, `m_sceneKey`) | Which scene do the draws need? | Yes: emitter eligibility is part of what a scene holds but not of its key |
| Lighting capture (`RefreshLighting`, `Lighting.Capture`) | What lights the probes? | Partly: a face light's reach changes the masks but not the key |
| Drain (`Drain`, `OwesRelight`) | Lockstep: light as a function of scene, lighting and window | Yes: a current cell with bounce off is never listed, so it keeps a correction a cold run clears |
| Centre lights (`SelectProbeLights`) | Which traced lights does a probe's centre test? | Yes: on overflow the nearest win, even ones that reach no receiver, and a dropped light reads visible |
| Refill (`RefillRound`) | Which window slots lack their cell? | Yes: a landing during the scan is subtracted twice |
| Change tree (`ChangedBoxes`, `m_changes`) | What did a scene change reach? | Duplicate of the change record's box door |
| Reader cameras (`CaptureViewCameras`, `CoversReaders`, `HasReceiver`) | Which probes can a viewer read? | Duplicate of `SdfMeshDemand` |
| Light scan (`Lighting.Capture`, `SelectProbeLights`) | Which lights reach a place? | Duplicate of `SdfLightGrid` |
| Probe visibility for directionals | Is a directional light seen from here? | Overlaps the shadow cascades on the near receivers |
| Reservation (`Reserve`, `TraceEstimate`) | Will the work fit in memory? | Partly: its own trace roster, and keyed light-mask buffers are left out |

## One model

### A probe has a record, a dependency and a deadline

A probe is addressed by its level and world cell, as today. Three things are
kept apart:

- **The record:** what readers see (the device's feedback slot, and on the host
  the cache entry and the slot key).
- **The dependency:** the geometry serial, the hit slot and its token that the
  record's fixed hits were traced under.
- **The deadline:** when the light it shows stops being within its level's age
  bound under the current lighting.

A change to the inputs (geometry, lighting, windows, era) changes what is owed.
It never rewrites a record by itself. Only an accepted job does.

### One work list

The worker lists the cells that owe work and **classifies each before anything
is charged**:

- **Trace:** no hits it can use (no owner, or a change meets its placement
  region).
- **Relight:** its hits stand (no remembered change reaches their recorded
  reach), or only its lighting is stale.
- **Check:** a change reaches its rays' reach but not its placement. Only the
  device's selection (`sdf-probe-select`) can say whether a ray meets it.

A trace is priced as one trace unit, which includes the relight that makes its
record. A relight and a check are priced as one relight unit. When the device
turns a check into a trace, the difference is charged against the trace bank.
A bank may go into debt by at most one batch, and later grants repay it.

The list carries each entry's deadline, the time its light leaves its bound, so
the readiness below reads what is still owed without listing again.

Bounds:

- One listing visits each window cell once.
- One batch holds at most `DrainBatchProbes` probes.
- At most `RelightsAhead` batches wait on the device.
- A device job is cut to the live frame allowance at the kind's measured rate.

### One publication door

**The invariant.** The views, the relights, the readback and the volume's own
bookkeeping all name the same accepted generation of every record. A reader
never finds a record the volume has not accepted, and what the volume accepts
reaches every reader whole and in order.

**The door.** `SdfMeshIrradiance.Accept` is the one place a relight's results
become the volume's record, and the one place a generation begins. It works
with the one job that writes what readers see,
`SdfMeshProbeGpuWork.RecordPublish`. Publication is generation-indexed, in four
steps:

1. **Relight into a stage.** A batch's relight jobs write their results into a
   stage (`SdfMeshProbeGpuWork.Stages`), a buffer no view, relight or read
   binds. A trace writes its hits into a fresh hit slot no cell owns. So an
   answered batch has changed nothing a reader can find, and a batch that is
   cancelled, refused or superseded leaves nothing reachable.
2. **Accept on the host.** Once the batch has answered, `Accept` decides each
   row in one hold of the gate. An accepted row's cache entry, slot key and, for
   a trace, hit slot owner change together. Every step of a row that can fail
   (`ProbeCache.TrySet`) comes before the row's first change and changes
   nothing where it fails. The rows accepted take the next generation
   (`m_generation`), which each cache entry carries (`ProbeData.Generation`).
3. **Publish in one step.** The accepted rows, and no others, are copied from
   the stage to the feedback table, its list plane, the hit cache's results and
   the light masks by one publish step (`SdfMeshProbeGpuWork.Publish`), recorded
   in one submission on the queue the views and the relights share. The service
   admits a step only as the generation after the one its table shows
   (`TryTakeStep`).
4. **Show.** When the device has run the step, the volume notes it
   (`NotePublished`): the views' signature moves, and the volume stops reading
   as unsettled.

What enforces it:

- **One writer.** `RecordPublish` is the only job that writes a record, a list,
  a mask or a cached result. A relight writes its stage.
- **One order.** A publish step is a call of one part on the worker's ordered
  door (`SdfMeshProbeGpuWork.Publish`, `Fill`). The service runs every part of
  a call after exactly the calls begun before it. So a job the worker builds
  from the volume's state reads a device that shows that state's generation,
  however the batch was cut and whenever its parts ran.
- **No lost step.** A step handed back before any of it reached the queue is
  offered again ahead of every other job. A step that cannot run ends its
  publication (`LosePublication`). The worker leaves a listing only once it has
  waited out every step it began, and a generation still accepted and not
  shown then ends the publication too (`FinishPublishing`).
- **Nothing outlives its publication.** `EndPublication` is the one writer of
  the publication's serial. The slot keys lie in words made for one publication
  (`VolumeWords.Publication`), the hit slots and their owners are kept for the
  publication the worker listed under (`FitGpuHits`), and the device table is
  made for one publication (`HoldsFeedbackOf`). So an ended publication leaves
  no key, owner or record standing, and nothing has to be cleared in place.
- **A read names its generation.** A record read answers with the generation
  the device showed as it read (`ReadRecords`). The host describes a cell only
  when its entry was accepted at or before that generation and the cached
  output carries the entry's relight revision.

Where it stops:

- A view reads the device's generation, which trails the volume's by the steps
  in flight. It is always one the volume accepted. The volume reads as
  unsettled (`Dirty`) until the device has caught up, so a settled reading and
  a lockstep frame see every generation accepted.
- `TrimGpuHits` drops the hit owners of cells outside the windows. Such a cell
  is traced again when a window returns to it.
- A volume traced on the host has no device to trail. It shows a generation in
  the hold that writes the accepted rows' records into its words, so it reads
  as unsettled while its cache holds rows its words do not.

What it costs, at the High tier (73,728 slots):

| Storage | Bytes |
|---|---|
| Feedback table (a record of 243 words and a list of 16 a slot) | 72.8 MiB |
| Hit cache (430 words a hit slot, 90,112 slots) | 147.8 MiB |
| One stage (384 words a row, `DrainBatchProbes` rows) | 12.0 MiB |
| Stages, one for each batch on the device at once (four) | 48.0 MiB |

The stages are what the door costs in memory, charged to the lighting
reservation (`Reserve`): a batch's results wait in a stage until the host has
accepted them, and up to four batches wait at once (`RelightsAhead` and the one
being built). A design that published from the relight's own job would hold one
stage, 36 MiB less, and is the design this one replaces because it shows
results before they are accepted. The other correct forms cost more:

- A second copy of the table to flip between costs 72.8 MiB, and still has to
  carry forward the slots a batch did not write.
- An index word a slot, flipped to publish, needs the same spare rows as the
  stages and adds a dependent read to every probe the views fetch, on the frame
  path.

The publish step copies 399 words a row (record, list and cached output),
which any publication of a row must write once, so the door adds no copy. It
adds a submission: one more job a batch through the service's four slots,
priced by its rows and the slots its keying rebuilds (`TryTakeStep`). A batch's
light is shown one service take after its answer is read. The step's GPU time
and that delay are not measured here.

Reading a relight's answer back still copies every result word to the host
(12 MiB a full batch), of which the host reads the light list and the moved
flag; cutting that is open.

### One readiness, published through residency's record

The residency plan (on `lane/residency` until it lands)
owns the readiness record: one ticket per content key, with milestones through
ready, empty, refused or failed. Probe lighting builds no record of its own. It
computes one verdict for its volume and publishes it as the milestones of its
ticket. Until that record lands, the verdict reaches its readers through one
adapter, `SdfMeshIrradiance.Readiness` (an `SdfProbeReadiness` value). Moving
it onto the record is then one change.

What lighting needs from the record:

- A ticket per residency's lighting product, whose content key changes with the
  volume's layout and era.
- Three milestones besides the record's outcomes:
  - **lit**, which the edit clock waits for;
  - **settled**, which a reading waits for;
  - **behind**, a standing device shortfall, reported apart from refused and
    failed because waiting does not end it.
- Milestones that can move backward. A light that starts moving takes a settled
  volume back to lit.

Residency's record as `lane/residency` shapes it (`SdfResidencyReadiness`,
`SdfProductReadiness`) is scene-wide and mesh-shaped. Its milestones run from
requested to rows published, and its outcomes are pending, ready, empty, refused
or failed. It lacks four things lighting needs:

- **No lighting ticket.** There is no product keyed by the volume's layout and
  era. A relayout or an era start must open a new ticket, so a reader waiting on
  the old one is not answered by the new volume's state.
- **No lit, settled or behind milestones.** Their order is not the mesh
  milestones' order, and behind is neither refused nor failed.
- **No movement backward.** The mesh milestones only advance within a
  generation.
- **No deadline.** A reader that asks "when" needs the oldest readable debt's
  deadline (`debt-due=`), not only the current milestone.

The verdict has three parts:

- **Lit** is what the edit clock waits for. No settling term holds, or something
  moves and the owed work is within its bound.
- **Settled** is what a reading waits for. Lit, and at rest no history fill runs
  or is owed.
- **Behind** is the device's own shortfall. Something moves and owed work is past
  its bound.

The relight's verdict is read live. It comes from the earliest deadline among:

- the listed entries not yet landed, held as a suffix minimum over the list's
  order and read at the worker's cursors;
- the probes the listing deferred by phase;
- the first capture newer than the list, at its capture time plus the finest
  bound.

The verdict therefore turns at the deadline, not at the next listing. A probe
that lands takes its deadline with it. A deadline that passes while no term
holds (a probe deferred by phase, whose wake a later staging turns into work)
still keeps the volume from settled (`relight-due`). The listed lighting and its
deadline are published together, under the gate the verdict reads them under.

The geometry's verdict is read the same way. Each geometry event (a window
move, a scene install, a layout change) is stamped with its time in a short
ring. A listing pays every event up to the one it was listed under once all of
these hold:

- its traces have all landed and been published, with no cell refused for room
  since the listing;
- it holds no check entry that could still become a trace;
- no refill is owed.

A listing with a check pays only when a later listing finds nothing owed. The geometry debt's age is the age of
the oldest unpaid event. A chain of quick moves each paid promptly is therefore
never behind.

### Viewers come from residency's demand snapshot

The residency plan also owns the display demand snapshot: what each seat,
portal, sky view and camera needs. The windows, the reader cameras and the
first-light test read their viewers from it, and the volume keeps only its own
support margins (a receiver's reach and the bounce's reach). Until the snapshot
lands, every viewer read goes through one adapter, `CaptureViewCameras`, which
today fills from the frame's shown views. The camera samples and the
reservation still count the frame's views; they move to the snapshot with it.

What lighting needs from the snapshot:

- For each viewer: its eye, its frustum (as `CameraSnapshot.MaySee` reads it)
  and its far distance.
- Which viewers are shown now, and which are anticipated (a camera easing toward
  a wall, a portal about to open). The windows prefetch for anticipated viewers.
- A revision that moves only when a viewer's camera moves, so a still frame
  reads it without walking it.
- A priority among viewers, so the finest window does not lean on the first
  view by list order.

Residency's snapshot as `lane/residency` shapes it (`SdfDisplayDemand`, one
`SdfDisplayObserver` a viewer) carries each viewer's camera, which gives the
eye and the frustum. It carries the pixel height, the kind (rendered, borrowed
or anticipated), the source and the cut revision, which the camera samples key
on. It lacks three things:

- **The far distance** a viewer reads to. `CameraSnapshot.MaySee` takes it as an
  argument, and lighting needs it per viewer.
- **A priority.** Until one exists, the window anchors on the first rendered
  observer, as it anchors on the first view today.
- **A revision that moves only with the cameras.** Without it, a still frame
  compares every observer to learn that nothing moved.

### Identity: what a scene holds

A scene's identity is its draws' key and the emitter eligibility of its
materials under the frame's appearance (`SdfMeshIrradianceScene.Emits`). A
material that comes to emit, or stops, makes the next scene build due with the
same draws. The build reuses every geometry, and the empty change tree leaves
every hit standing, so the edit costs a relight and no retrace.

### Lockstep

A drain lists every probe of the windows. Its first pass relights each from no
correction, history or draw count, whatever the bounce setting. A lockstep
frame's light is then a function of its scene, lighting and window alone. Three
things keep it so:

- **Every row is accounted for.** `Accept` is the one door a row is accepted
  through, and every row a batch held that did not pass it is counted
  (`NoteRefused`), whatever refused it. A pass with one counted certifies
  nothing: the drain stops before it prunes or keys, and the volume stays owed.
- **A stop for room makes progress.** The drain asks each level's cache for the
  room its listing adds before it relights anything (`RoomFor`). A cache
  without it keeps the demand until its upkeep has published a table that holds
  it (`ProbeCache.Request`), and the drain waits for that upkeep before it
  returns, so the next drain meets the room and never the same refusal. A
  write that replaces a key the cache holds needs no room.
- **What a relight reads is fixed by order.** A batch reads the device's volume
  with the publish steps begun before it and no others. The worker takes a
  batch's answer, and begins its step, only at fixed points of its own order:
  once more than `RelightsAhead` batches wait, before a batch that traces, and
  as a pass ends. So a batch of a pass reads the steps of the batches accepted
  before it was begun, the same ones in every run, and each pass ends with the
  device showing every generation it accepted.

Within a pass a batch therefore reads the batches up to `RelightsAhead` behind
it as they stood before the pass, so the bounce crosses a pass a little more
slowly than it would if every batch read the one before it.

What a cache's reader finds changes only at a write, at a retention's start and
at a clear (`ProbeCache.Shown`). A retention hides every entry outside its box
as it starts, so no entry a drain listed disappears while the drain runs.

### Lights a probe's centre tests

A traced light is a candidate for a probe's centre only where its reach covers
a receiver the probe answers. Among the candidates the nearest win, ties broken
by light index. Overflow counts only candidates dropped. A face light's reach
joins the local key, since the masks read it.

## What each system becomes

| System | Becomes | Step |
|---|---|---|
| `List`, `ListGpu`, `WorkList`, credits | One walk (`List`) classified by one hook (`ClassifyHits`), priced as one list | 3 |
| `SelectBatch` | Kept as the device's half of classification, for check entries only; `Affected` is the CPU's half | 3 |
| `KeepsGpuScene`, `KeepsGpuPublication`, `KeepsGpuCommit` | Two doors: a trace or structure job stands by its scene, and every job that reads or writes the publication (relight, selection, camera sample, record read) by its scene and publication serial | none |
| `AdoptGpuHits`, `FreeUnadoptedGpuHits` | Moved into `Accept`; the pre-check adoption is deleted | 1 |
| `LandBatch`'s whole-batch `Stands` drop | Deleted; `Accept` decides per row | 1 |
| The commit in a relight's last job, and the cache's promised room | Deleted; a relight writes a stage, and `Publish` copies what `Accept` accepted. The cache keeps a demand instead of a claim (`ProbeCache.Request`) | 1 |
| `Measure`, `m_behind`, `m_cycleStart`, `m_ageMedian`, `m_ageMax`, `m_listAgeMax`, `m_listAgeCount` | Deleted; `Readiness` reads deadlines live. Age figures come from `DescribeLevelAges` at the read | 2 |
| `m_geometryClearAt`, `NoteGeometry` | Deleted; the geometry event ring | 2 |
| `Converged`, `MeasurementPending` | Read the one verdict's lit and settled, named apart, through the `Readiness` adapter until residency's record carries them | 2 |
| `StaticKey` alone as scene identity | Joined by the eligibility digest | 4 |
| `OwesRelight`'s drain path | Every probe for a drain | 5 |
| `SelectProbeLights` | Reach first, then distance | none |
| Refill's count | Exact, one door (`NoteLanded`) | none |
| `RelightRays` | Prices a point light by its range plus the probe's reach, as the shader tests each hit | none |
| `ChangedBoxes` | Read from the change record's box door once the trace scene builds incrementally ([change record](change-record.md#steps), step 1) | 6 |
| `CaptureViewCameras`, `CoversReaders`, `HasReceiver`'s cameras | One adapter (`CaptureViewCameras`) now, residency's display demand snapshot once it lands, keeping the volume's own support margins ([decision 9](streaming-and-memory.md#decision-9-lighting-reads-the-same-demand-and-pays-on-demand)) | 7 |
| The light scans | A query of `SdfLightGrid`'s conservative bounds for a probe's hit extent, with emitting patches and openings entered at their range | 8 |
| Directional visibility | Stays in both systems: the cascades answer near on-screen receivers, the probes answer offscreen hits and bounce. Shared: caster identity and light roles | none |
| Reservation | Charges the light masks at their bound and the camera cache for every view and medium (`MaskBytesOf`); the trace roster still comes from its own cursor (`TraceEstimate`) until the incremental trace scene gives one roster | 6 |
| `WindowAnchor`'s look-ahead and the middle level's 4 by 2 by 4 m spacing | Authored (`render.indirect.window`, `SdfIndirectWindow`) with a neutral default: centred, 4 m on every axis. The standard authors the look-ahead and the storey spacing | none |

## The bounds

| Cost | Bound |
|---|---|
| One listing | The window's cells, once each, plus each cell's change walk (depth 12, 16 changes) |
| One batch | `DrainBatchProbes` probes; a relight job is cut to the frame allowance by its predicted rays, which price a point light wherever its range reaches a hit (`RelightRays`) |
| Batches waiting | `RelightsAhead`, each in a stage of its own (`SdfMeshProbeGpuWork.Stages`) |
| Publish steps in flight | One for each batch landed and not yet shown; the worker leaves a listing only once the device has run them |
| A check charge past the bank | One batch's probes of debt |
| Geometry event list | 64 events; the oldest two merge, keeping the older time under the later serial |
| Camera and medium sample | One sample a volume in flight, cut into jobs of the frame allowance, each origin priced by its mode (`CameraSampleRays`) |
| Retained cache tables | Two: writes and drains never grow the chain, and the upkeep publishes a growth or a retention only while no drain stands. A drain never waits for room: the head keeps a place for every entry its older table may still move in. Nothing is allocated under the gate: tables are made outside it, and the unlinked tables and the reader epochs' retired storage are lists threaded through their items |
| A hold of the gate by the cache's upkeep | `ProbeCache.StepSlots` slots; what a round retired is reclaimed outside the gate |
| Retired cache storage | Unbounded: reader epochs retire tables and blocks with no byte limit or backpressure (open) |
| A publish step the device refuses room for | Unbounded: the service hands the step back and offers it again each deferral interval with no expiry, and the worker waits for it as it leaves a listing (`FinishPublishing`). A refusal that persists should end the publication (`LosePublication`) after a bound; it changes memory admission, so it waits for [bake memory](bake-memory.md)'s single owner (open) |
| A light rank change | Rekeys the slots of each level whose table changed, priced a unit a slot; masks take the volume's slots times `MostMaskWords` |
| A level's light table | `MostLights` lights, nearest the window first |
| Scene snapshot on the frame thread | One copy of the static rows a build, and builds are paced by `PendingSceneInterval` and the trace's progress |
| Lighting capture on the frame thread | The lights and the sky's fixed texels, at most once per `LightingInterval` unless a converging frame asks |

The last two are bounded by content, not by a fixed figure (step 10).

## Steps

Each step deletes what it replaces and builds the projects it changes. The
publication door, the live readiness, the priced list, emitter identity and the
lockstep drain stand; three of them owe a check read in a World:

2. **Readiness.** *Check:* with a day-driven light and a small relight grant
   (a quality table whose `indirectBudget` is small, since a device's table
   replaces the world's budget), the settled stamp first turns partial at the
   first stale probe's deadline (`debt-due=` reaching zero in `world.budget`),
   not at the next listing.
3. **The priced list.** *Check:* after a local scene edit, the trace counter
   rises only by the cells the edit's boxes reach.
4. **Emitter identity.** *Check:* in the light lab's night room, a material
   edited from no emission to emission lights a nearby surface on the edit
   alone (`world.probe` at the receiver), with `sdf.mesh-gi.traced` unchanged.

A lockstep drain's light is compared only over the same windows: a window that
left and returned can stand at another place (its placement keeps the camera in
its middle), and then the light differs where the windows differ.

6. **The light reads the change record** (with the incremental trace scene).
7. **The windows read residency's demand snapshot** through `CaptureViewCameras`.
8. **The light grid answers which lights reach a probe.** `SdfLightGrid` bins
   the frame's shaded lights (`m_shadedLights`) by range into a world-space grid,
   with dynamic-slot and unbounded lights in a global prefix. Lighting's
   candidates are its capture's traced lights, tested by `VisibilityReach` plus
   a receiver reach (`ReachesProbeReceivers`); face lights' reach comes from the
   face packer. The query needs three things before it can replace the scans
   (`LightTablesOf`, `SelectProbeLights`, `Lighting.Capture`'s walk, the hit
   shading's walk):
   - a host box query on the grid (global prefix, then the cells the box meets,
     each light once by `IsFirstVisit`);
   - a proof that a light's binned extent covers its `VisibilityReach`, or a
     separate grid of the capture's lights binned by that reach;
   - emitting patches and openings entered at their range.

   The device half (the hit shading's walk in `sdfProbeShade`) reads the same
   grid as the views do.
9. **Retired storage is bounded.** The reader epochs refuse a retirement past a
   byte limit, and the cache writes it would back wait, as a missing table does.
10. **The frame thread is bounded by a figure.** The scene snapshot
    (`StartSceneBuild` copying every static row under the gate) and the lighting
    capture are bounded by content today. Step 6's incremental trace scene keeps
    the snapshot as the row journal changes, so a build copies only the rows that
    changed. That bounds the snapshot by the journal's run limit
    (`GpuRegion.MaxCopyRuns`). The capture is bounded by `MostLights` a level
    once step 8 reads candidates from the grid.

Steps 6 to 8 merge this system into others. Each needs the other system's
owner to agree its query, so each is built when its owner's area is ready.

## Open defects

A cross-family review of the fixes that answered the door's third review found
these, each argued from the source and none reproduced. The readiness ones go
into residency's readiness record, which replaces the verdict's adapter, rather
than into patches of the adapter.

The readiness verdict:

- `[medium]` A trace paid late can age into the next window. `PayGeometry`
  refuses while a trace's publish step runs (`m_tracesPublishing`), and
  `NotePublished` never pays it after; a camera that moves again before a
  trace-free listing leaves the old event's time on the new window, and a
  repeat of that reads `moving-geometry-behind` though every window was shown
  in time. Pay the held event when the last step is shown.
- `[medium]` A completed publish step can keep the debt overdue: `PublishDebt`
  folds the steps in flight into one deadline that only the worker refreshes,
  so a step shown while `FinishPublishing` waits on a later one keeps its
  deadline until the worker's next `PublishDebt`.
- `[medium]` A reader set that grows without a window moving (`CoversReaders`
  failing) is window motion with no geometry event, so the traces it owes never
  age into `GeometryBehind`.
- `[low]` A relayout can count as window motion through the reader coverage
  test, which measures the held cameras against the new layout's guard.
- `[low]` An age target taken away leaves the deadlines the old one gave in
  force, and the `relight-due` branch reports behind without testing `Bounded`.

The readers:

- `[medium]` Held camera and medium light outlive their publication: a camera
  sample read under an ended publication no longer answers, but
  `CameraSampleReach` does not move, so `SdfCameraSampleHold` and
  `SdfVolumeLight` keep what they derived from it until a new sample lands.
- `[medium]` On the host path a camera sample (`TrySampleCamera`) and
  `LightVisibility` read cache entries `AcceptRows` changed before
  `StoreLanded` shows their generation.
- `[medium]` The readers-filled certificate (`m_readersFilled`) does not count
  a bounded medium's sample point: a medium whose centre stands just outside the
  views' support can have its cage's corners left unwritten while the camera
  sample gathers them.
- `[low]` A camera answer of several origins is enqueued part by part, so a
  publish step can fall between its parts and the answer mix two generations.

## The readings that decide it

- The audit's two lab checks (steps 2 and 4) on the light lab.
- The gallery exhibits probe lighting reaches, read as their plaques say: the
  flaw's tube lights on each storey, the lamps and the emissive marquees (the
  nave's sunlit bounce reads as its plaque says).
- On the debug world's benchmark route:
  - frame time, with `sdf.mesh-gi.gpu-*-nanoseconds`;
  - `sdf.mesh-gi.traced` and `relit`;
  - the readiness verdict per chapter.

---

[Plans](README.md) · [Illumination](illumination.md) · [System map](system-map.md) · [Change record](change-record.md)
