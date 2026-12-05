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
| Landing (`LandBatch`, `StoreLanded`) | Which results become the published record? | Yes: it drops a batch whole when the window moved, while the device has already committed the cells both windows share |
| Device commit (`RecordCommit`) | Write records, lists and history to the device | Yes, with landing (above) |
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

Publication is one transaction with two halves, decided by the host before the
device writes anything:

- **Decide** (`PromiseBatch`, under the gate, before the relight is submitted).
  Each cell gets its volume slot as its destination, or -1 where its probe
  failed, its cell has left its level's window, or its level's cache cannot
  promise room for it (`ProbeCache.Promise`). The device commits exactly the
  destinations named; a -1 row writes nothing.
- **Install** (`Accept`, in one hold of the gate once the device has answered).
  If the batch's publication no longer stands, the batch is refused whole. Every
  job of that publication is cancelled, and its feedback table is retired with
  it, since the table's identity is the publication (`HoldsFeedbackOf`).
  Otherwise exactly the destinations named are installed: the cache entry (with
  the room promised, so it cannot be refused), the hit owner for a trace, and the
  slot key, written in the same hold. A cell whose window moved since keeps the
  record the device wrote at its slot.

A trace's hit slot becomes the cell's owner only at `Accept`. `BeginRelightGpu`
gives the trace a token but changes no ownership. A refused trace's fresh slot
is freed when its batch ends, and its relight's cached output is inert: the
next relight reuses it only when its revision matches the host's record.

Invariant: the host's record of a cell (cache entry, slot key, hit owner) and
the device's feedback for that cell change together, decided at `PromiseBatch`
and installed at `Accept`. What enforces it:

- the destinations are the one list both halves read;
- the cache's promised room makes an install unrefusable;
- the feedback table's identity is the publication.

Where it stops:

- `FitGpuHits` and `TrimGpuHits` also clear hit owners, for a resized cache or
  cells that left the windows, whose slots the device no longer names for them.
- A job that faults after the device committed leaves the host one batch
  behind. Its cells are listed again.
- A cache write refused because a block it names has retired is not covered.
  The design holds that a landing whose window stood never meets one; nothing
  checks it.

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
correction, history or draw count, whatever the bounce setting. A pass that
publishes fewer cells than it listed (a cache with no room yet) certifies
nothing: the drain waits for the upkeep and the volume stays owed. A lockstep
frame's light is then a function of its scene, lighting and window alone.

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
| `LandBatch`'s whole-batch `Stands` drop | Deleted; `Accept` decides per cell | 1 |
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
| Batches waiting | `RelightsAhead` |
| A check charge past the bank | One batch's probes of debt |
| Geometry event ring | 64 events; the oldest two merge, keeping the older time |
| Camera and medium sample | One sample a volume in flight, cut into jobs of the frame allowance, each origin priced by its mode (`CameraSampleRays`) |
| Retained cache tables | Two: writes and drains never grow the chain, and the upkeep publishes a growth or a retention only while no drain stands. Table storage is never allocated under the gate. The managed queues and the reader epochs' lists can still grow under it (open) |
| Retired cache storage | Unbounded: reader epochs retire tables and blocks with no byte limit or backpressure (open) |
| A light rank change | Rekeys the slots of each level whose table changed, priced a unit a slot; masks take the volume's slots times `MostMaskWords` |
| A level's light table | `MostLights` lights, nearest the window first |
| Scene snapshot on the frame thread | One copy of the static rows a build, and builds are paced by `PendingSceneInterval` and the trace's progress |
| Lighting capture on the frame thread | The lights and the sky's fixed texels, at most once per `LightingInterval` unless a converging frame asks |

The last two are bounded by content, not by a fixed figure (step 10).

## Steps

Each step deletes what it replaces and builds the projects it changes. Steps 1
to 5 owe only their check, read in a World.

1. **The publication door.** `Accept` decides per cell and owns hit adoption.
   *Check:* walking the light lab's corridor, `sdf.mesh-gi.gpu-cancelled` stays
   flat across window moves, and `sdf.mesh-gi.traced` for a still scene stops
   rising once the windows rest.
2. **Readiness.** Live deadlines, the geometry event ring, Lit and Settled
   named apart. *Check:* in the light lab with a day-driven light and a small
   relight grant, the settled stamp first turns partial at the first stale
   probe's deadline (`debt-due=` reaching zero in `world.budget`), not at the
   next listing.
3. **The priced list.** Classification before charging, and check entries
   charged as relights. *Check:* after a local scene edit, the trace counter
   rises only by the cells the edit's boxes reach.
4. **Emitter identity.** *Check:* in the light lab's night room, a material
   edited from no emission to emission lights a nearby surface on the edit
   alone (`world.probe` at the receiver), with `sdf.mesh-gi.traced` unchanged.
5. **Lockstep lists every probe.** *Check:* two lockstep captures of the same
   scene, lighting and window, one taken cold and one after the background
   history filled, hash equal.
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

## The readings that decide it

- The audit's two lab checks (steps 2 and 4) on the light lab.
- The gallery exhibits probe lighting reaches, read as their plaques say.
- On the debug world's benchmark route:
  - frame time, with `sdf.mesh-gi.gpu-*-nanoseconds`;
  - `sdf.mesh-gi.traced` and `relit`;
  - the readiness verdict per chapter.
- A Vulkan boot of the light lab.

---

[Plans](README.md) · [Illumination](illumination.md) · [System map](system-map.md) · [Change record](change-record.md)
