# Mesh irradiance

The GPU relight, CPU reference and views shader share one probe lookup. Read this before
changing indirect light, probe visibility, the volume boundary or the camera sample. The exposure
meters each view's image (`SdfExposure.Meter`, the composite's histogram), never the volume; local
adaptation still reads the volume's gather at each surface.

`host.memory owners 0` reports the trace hierarchy under `sdf.mesh-gi.trace-scene`,
the arrays used to build it under `sdf.mesh-gi.scene-build`, the CPU slot
keys (full records on the CPU reference path) under `sdf.mesh-gi.volume`, the probe caches' tables under
`sdf.mesh-gi.probe-cache`, and the hit and light blocks their entries name (with
a batch's passing hit words and bounded query payloads) under
`sdf.mesh-gi.probe-blocks`. With the residency's mesh library allocator (the
World's), the volume's keys and the blocks live in native storage in the native-allocator row, freed through the
volume's reader epochs (`SdfMeshIrradiance`'s `m_blocks`); the geometry owns only its hierarchy metadata.
Mesh planes are borrowed under `SdfMesh.Held` for builds and CPU queries, never copied into the scene. A geometry
reused by two scenes keeps one charge until its last scene releases it. A host refusal leaves the installed
scene available and the volume retries on its scene-build cadence. The GPU
upload retries its refused chunk before publishing the new root.

The software trace device law compares scene instance and original
mesh triangle ordinals through a diagnostic output separate from the hit words.
Hit/miss, material, normal bytes and back-face flags are exact; distance and
reconstructed position use a scene-scale FP32 bound with a grazing-incidence
factor (`SdfMeshIrradianceTraceDeviceLawTests`). A different triangle must itself
intersect within that bound; the law reports near ties and rejects more than
0.1% of rays. It also skips a top-level subtree and requires rejection on each
backend. Runtime trace, relight, selection and camera-sample queries use
`SdfMeshProbeGpuWork` on the residency's shared `SdfGpuWork` service on both
backends. CPU `TraceHits` and `Relight` remain reference/diagnostic paths;
placement still uses CPU nearest-surface and short clearance queries.

The trace device law also dispatches the production relight kernel with
miss-only cached hits and 32 shadowing directionals, isolating its any-hit
light bits. Every bit must equal CPU `Unblocked`, including the empty scene;
both that output and nearest-hit tracing assert zero overflow. Writable
fixture buffers are device-local, with explicit upload/copy/readback ordering.

Boolean visibility uses `sdfProbeOccluded` through the same `sdfProbeWalk` node
and triangle tests as `sdfProbeIntersect`, returning at the first accepted
triangle. `probeClear` uses that entry for shadows, light bits and the meter.
The CPU twin is `Unblocked` through `Walk` and `ILeaves` any-hit leaves. A ray
toward a point light (`probeClear`'s `toward`, the CPU's `ReachesLight`) is
blocked only by an open instance or a face of an enclosed solid that it leaves
through (`SdfMeshProbeTrace.SolidWord`, `sdfProbeBlocksLight`, `TriangleLeaves`'
`leaving`), so the solid holding a light never hides it; the ray-query build
tests that rule on each candidate rather than with a hardware facing cull, whose
winding convention differs between the backends. A point light's bit is that
ray from the probe's centre at any distance: it never reads the light's power or
range, and every traced light is traced, a dark one included, so a light a rule
switches on or brightens shows at once.
`Hierarchy.BuildNode` bounds both hierarchies to `StackDepth - 2` edges from
the root, switching to median splits when only a balanced subtree fits and
refusing a named hierarchy that cannot fit. Walks check before pushing and
count `sdf.mesh-gi.traversal-faults`; CPU overflow also throws. GPU walks also
stop at `SdfMeshProbeTrace.MaxWalkSteps` node visits across both levels and
count the same assertion, so a single-child cycle cannot hang a dispatch. GPU jobs reset
and read the assertion word after the job's logical output under its fence.
The entry point supplies its generated result stride; retained slot capacity
can grow without moving that word or causing a readback of unused capacity.
The device law injects an overdeep hierarchy into a larger output allocation
and requires the assertion to count it on both backends. Reset copies use
`CopyWrite`, followed by shader read/write access for the atomic increment.
`puck mesh scene` reports top/geometry depth and forced median splits. The
degenerate-bounds scene law reaches depth 62 and compares nearest and any hits
with brute force, with zero overflow.
The scene command reuses `LevelsOf(High)` and `SdfMeshProbeDepth.RayDirections`,
so its comparison traces use the volume's actual finest window and quadrature.
Its `tree-hash` hashes the exported tree as the trace walks it, so a change
that claims to leave the scene alone compares base and head CLIs run back to
back over the same store (a booting World adds meshes to it). The scene's draws,
entries and top nodes are rented and go back to the pool at its last claim
(`SdfMeshIrradianceScene.Content`, shared with the `WithoutRetained` copy): a
new reader of a scene or its GPU export holds a scene claim for as long as it
reads, or it reads an emptied scene. The top level's braid order follows leaf
position, not the parallel build's node numbering, so a scene builds the same
tree on every run.
`world.budget` samples per-level median and maximum lighting ages when read,
in addition to the work-list cycle's combined ages.
Both work lists use the existing `Puck.Maths` three-way Morton interleave on
window-relative cells. Trace/relight class, lighting age and level retain their
priority; within each eight-cell radial band the order is spatial. A drain
still lists every cell and uses the same spatial order within each level.
For changing lighting, selection visits a stable cell phase every 1/4/8
completed sweeps by level. Phase uses the sweep ordinal, since lighting
versions can jump by a multiple of the period between sweeps and revisit the
same phase indefinitely. The sweep holds its initial phase
across empty or interrupted listings; a newer batch lighting never fills the
deferred phases within that sweep. A probe relit in the current sweep under
lighting since replaced is due at once, subject to its phase, so a lighting
change never waits for the sweep to end; a change within a sweep turns
interleaving on for the rest of it, and the next sweep interleaves too.
`SdfMeshIrradiance.OwesRelight` selects light updates on both paths. Missing
geometry, rebase and unwritten cells bypass the phase. The GPU validates each
selected hit allocation and decides whether its rays need tracing.
The worker lists again whenever the lighting version moves (`Work`'s
`m_listLighting`), rather than resuming a list made under the old lighting.
The bound is the authored age target times that level's interleave and is
reported in `world.budget`. A sweep beginning under the same lighting version
as its predecessor visits every phase so bounce propagation cannot stop on an
unvisited phase. The
CPU reference uses the same eligibility rule. A drain requests exact inputs for every cell and resets every bounce receiver.
Partial interleaved sweeps neither certify convergence nor consume the
full-window `MaxSweeps` limit.

A capture that replaces the one before it past steady motion (a clock
scrubbed, a lamp switched, a sky recoloured, a light or a material edited) is a
jump (`Lighting.Jump`, `Jumps`): a directional turned or changed past its
bounds, a lit sky texel's channel changed by more than `JumpShare`, or the local
key moved. A jump clears every relit probe's correction, which was measured
under the light it replaced; a sky step that kept it would hold the old sky's
correction under the new sky for good, since a relight under held lighting
samples none. A jump of the light itself (the directionals, or the lights' key, which leaves the scene's materials out
so that groups landing with new materials move nothing) starts a new lighting
epoch (`Lighting.Epoch`). Every probe relit under an earlier epoch is due
(`ChangeOf`), and its key word's low bits (`SdfMeshIrradianceProbe.EpochMask`)
say so: the relight's bounce, and the bounce a camera sample's own trace
reflects, read only probes of the current epoch (`sdfMeshIrradianceHolds` under
`SDF_MESH_IRRADIANCE_EPOCH`, the CPU's `Current`), so light from before a jump
never reaches a probe relit after it, while the views and the camera sample's
corners read every written probe (`sdfMeshIrradianceWritten`): a reader keeps
what a probe last measured until its relight lands, and the camera sample is
never written into the volume. The one exception is the volume's floor
(`SdfMeshIrradianceParameters.Floor`, `sdfMeshIrradianceShown`): every reader,
the bounce included, treats a probe relit under an epoch before the floor as
unwritten. The floor rises only when the volume withdraws its light
(`SdfMeshIrradiance.Withdraw`), because the frame's settled delivery latch
refuses the label of what lit it (the screen openings' means carry their
reduction's label, `SdfWorldTables.OpeningLightsLabel`). A withdrawal also
drops the camera samples and forces a capture, whose relight reaches the
probes a view reads first (`OwedAfterJump`). The floor rides the w lane of the
finest level's spacing, in the views' pass block and in the relight's lighting
rows (`SdfMeshProbeRelight.FloorRow`), and follows the current epoch at a
quarter of the epoch's range, so the wrap check stays sound. A probe relit at night that read
the probes about its hits as they stood would carry the day's bounce indoors
for as long as the age budget takes to reach them, minutes on an overloaded
volume (`[sdf.mesh-gi] behind`). A probe whose support, grown by its level's
surface reach, meets a view's frustum (`OwedAfterJump`, `InAnyView`) owes the
views `JumpRelights` relights after any jump, ordered first and run on the owed
allowance (`OwesSeenRelight`), so what a view reads takes its first light after
the jump and the bounce of the light around it within those relights, not on
the age budget. A visibility test takes a probe's whole trilinear support, never
its centre alone: the view reads the probes about the eye and along the
frustum's sides. The volume's `[sdf.mesh-gi]` line, which `world.probe` prints,
carries `lighting-epoch`, `floor`, `withdrawals` and `seen-relights-owed`.
The combined ages remain diagnostic totals; `behind` compares each level to
its own bound and reports the worst relative overrun. Its needed relight rate
is the sum of each level's probe count divided by that level's bound.
Relight priority puts overdue probes first, then lighting-stale ones, then age
relative to the level's bound before level, capture age and spatial band.
Overload can exceed the targets; no probe retires on its own small change.
The worker shares its time evenly between the list's traces and its overdue or
lighting-stale relights (`Work`, by the wall time each part's batches took), so
a lighting change is relit while a coarse level's first fill or a refill still
traces; the remaining relights follow the traces.
Below the bound, age priority is weighted by 1 inside any residency view's
frustum and 0.25 outside all of them, and by 1.25 when the probe's last relight
moved past the existing convergence threshold. Overdue probes ignore these
weights. Camera snapshots come from the same frame as the work snapshot;
elsewhere cameras are excluded because their coordinates belong to another
world. The diagnostic additionally reports the first view's counts, median
and oldest ages against those outside that frustum at each level.

Every residency attached to one mesh region store keeps its scene words in that
store's `SdfMeshProbeScenes`: one `SdfMeshIrradianceScene.GpuArena` and one mapped
region, in which a geometry any number of clients' scenes name is placed once and
claimed by each of them, beside each client's own prefix (its two root words, top
hierarchy, braid entries and instance records). Only new geometry gets uploaded. A
worker packs the changed ranges into a bounded queue of
`SdfGpuWork.UploadChunkBytes` blocks, and `SdfMeshProbeScenes.RecordOwed` copies
as many blocks as the presentation's upload allowance holds (`SdfGpuWork.UploadAllowance`,
charged back as background payload, between one block and `SdfGpuWork.MostUploadJobBytes`)
into whichever residency's upload opens next, in the order uploads were begun, a
client's root words after its last chunk. Every probe query waits while a scene
uploads, so a selection after a scene change waits about the change's bytes over
the allowance in frames; `probe-scenes`' `largest-take` in `world.residency` shows
what one upload carried. No hierarchy serialization
runs on the frame thread. `SdfMeshProbeGpuWork.ServeSceneUpload` excludes queries
during replacement and publishes once the upload carrying the root words has
completed, freeing the old prefix and the geometries no claimant still claims. A
stale scene is withdrawn: its prefix is freed and its claims kept. Geometry retains
fence-proven chunk progress in `GpuArena.Complete`, and the next export resumes
its remaining words, so repeated roster changes cannot restart a large geometry. The
probe kernels read the root words at the base each traced dispatch pushes
(`sdfProbeRootWord`). Query
admission rechecks mesh residency and placement version after publication:
an intervening mesh relocation repacks instance addresses before any trace.
A changed mesh roster whose referenced vertex, index and material addresses
did not move owes no scene upload. The retained placement snapshot contains
only meshes that scene names.
`world.residency` reports completed scene changes, total payload bytes and the
last change's payload bytes, separately from staging allocation sizes.
Queries run several at a time across the service's slots (`SdfMeshProbeGpuWork`'s
`m_inFlight`), taken in submission order. A query that replaces, clears or fills
shared state (the hit cache, the camera-sample cache, the feedback volume's size, the
batch output) is exclusive: `TryTake` admits it only with nothing in flight and
admits nothing beside it, and a scene upload likewise starts only with no query
in flight. The scene and feedback regions stage through the taking job's own
service slot. Every job releases its readback when it is answered. GPU hit-cache allocations carry nonrepeating
tokens, checked by selection before reuse. The cache is sized to the published
tier (`HitCapacityOf`: the window's cells plus two fresh slots per probe a drain
batch places). A placed probe's trace job copies its hits into a fresh cache
slot on the device (the first trace and each trial into a slot of its own,
`PlaceBatch`); its relight adopts the slot it keeps (`AdoptGpuHits`) and the
cache pass stamps the token, so hits read back for the CPU's surface map are
never uploaded again. Placement traces every unresolved probe's next trials in
one round, doubling them each round from `FirstPlacementTrials` to
`MostPlacementTrials` within the cache's free slots, and keeps each probe's first
trial in order that lands outside; the CPU reference traces one a round and keeps
the same one. A batch's relight jobs each copy their results into the client's
batch output, and only the batch's last job commits every record into the
feedback volume, after the publication (`KeepsGpuPublication`) still stands as it
is taken and every earlier job of the batch ran; so every probe of a batch reads
the bounce the volume held before it, as the CPU reference does. The batch
lands only once that commit completed, then frame upload copies the ready slots
into the published GPU table. The device owns all runtime probe payloads. The CPU keeps cell keys,
placement and scheduling metadata, captured input identities and nearest-traced-light visibility entries;
`VolumeWords` refuses payload access on that path and `LightBlock` refuses cube access.
`RecordCommit` installs the previous-light history beside the hits at the same time as the records,
so an abandoned batch cannot affect convergence or local-light reuse. CPU gather and light queries
schedule `ReadRecords`, at most three eight-corner cages, and report pending until the fence answers.
The one receiver cache is replaced, not accumulated. `world.probe` additionally streams its CPU
reference's hit receivers through one fixed scratch and retains only their gathered RGB;
repeat the query after presentation advances. `query-readback-records` counts these explicit reads.
Once the device has answered a camera sample, the camera sample reads
the GPU kernel's small answer rather than traversing the hierarchy on the frame. A job whose scene's meshes
are not resident within `AdmissionWait` is cancelled like an obsolete one, so it
never holds the coordinator or the camera sample behind it without bound.

A relight's GPU time is rays, not probes: each hit texel traces toward every
shadowing light that reaches the probe, and a probe that cannot reuse its
local cube traces toward every point light in range. `BeginRelightGpu` predicts each
probe's rays and hands the batch to the probe service in one call, which cuts it
into jobs to background work's frame share at the relight's measured rate
(`RelightRaysWithinShare`): at most `RelightRaysPerJob` until a relight's
timestamps measure the rate (always, on a queue without timestamps), and at most
`RelightRaysCeiling` after. The coordinator keeps up to `SdfGpuWork.SlotCount`
jobs in flight across every call it has begun and not finished
(`SdfMeshProbeGpuWork.Begin`, `Finish`), sizing each as it is submitted, so a
call of many jobs, or several waiting relight batches of one job each, wait
about one round trip through the frame queue per slot-count of jobs. The service
log's `trace-jobs=[kind:jobs/units/latency(take:…/…f,flight:…/…f,gpu:…,price:…)]`
(in `world.residency`) shows a volume's jobs, their mean size and their mean
latency from submission to answer, split into the wait to be taken (in
milliseconds and frames passed) and the flight from the take to the answer,
beside the GPU time within it and the price the take charged; `world.counters`
carries the same as `sdf.mesh-gi.gpu-job-take-nanoseconds.<kind>`,
`gpu-job-flight-nanoseconds`, `gpu-job-take-frames`, `gpu-job-flight-frames` and
`gpu-job-price-nanoseconds`. `take-refusals=[reason:count,…]` follows, the
`allowance` reason with the mean price it refused and the room left. A take that
waits names admission (the budget's allowance, a pump-only host). A flight's
frames count the frames that passed (`SdfGpuWork.FramesPassed`), so a job taken
at a pump, inside the frame, reads one frame however short its flight in
milliseconds; a flight many frames past its GPU time names the queue's depth
behind the frames. The probe kinds that follow the mean (trace, relight,
selection, and the bake's lattices) price a job as a fixed part plus a part a
unit (`SdfGpuWorkRate`), since their jobs range from a few units to millions. A batch cut by probe count
alone (384 fresh probes beside the stage, 78 point lights in range of each) ran
one dispatch past the device timeout. The walk's step bound bounds one ray, never
a dispatch. A slow job prints `[sdf.gpu-work] slow`, a device loss lists the
jobs in flight, and a job whose walks stopped at their bound prints
`[sdf.mesh-gi] traversal faults`.

`SdfWorldResidency.LightingPending` latches convergence after preparation for
the whole frame, including the final meter. `SdfWorldPasses.WaitingOf` feeds it
to render-graph completion. A worker finishing later cannot certify an image
whose exposure was held. Readiness waits for the next prepared frame. A held
frame shows nothing new, so its staging drives the service
(`SdfGpuWork.Drive`): the thread waits on the host, with a deadline, for a
job's fence or a client's offer, outside the budgets that protect a queued
frame, and the host's wait between frames steps the work the same way. The
drive runs inside the frame's open batch (the render graph stages residencies
after `BeginBatch`), so before each wait it hands its jobs to the queue
(`IGpuSubmissionFence.HandOff`): a deferred job neither runs nor wakes the
wait until the batch's flush, which holds a drain to a job a frame. A withheld
residency's top-of-frame pump is unmetered too (`SdfGpuWork.Pump`'s
`withheld`), and `SdfWorldPasses.WithheldOf` has the
render graph record no pass of the view again until the hold ends
(`IRenderGraphPackageFactory.WithheldOf`), so the drain has the GPU. A view
with no completed image still renders once. A residency no scheduled render
reads is not staged, so its drain waits until one does. `world.residency`'s
`gpu-work` line splits the drives' wall time into fence waits, waits for a
client and steps; fence time far above the jobs' measured GPU time means
something else holds the queue. A done line's `seconds` counts from the moment
the volume first owed work (`SdfMeshIrradiance.Owe`), not from the hold. A
settled PNG must have a capture completion line after the main residency's
done line; a nested residency's done line is insufficient.

An unheld frame meters the volume's work on the presentation's one budget,
ordered across residencies by what the player sees. A residency's service draws
by its frame's share of the display's pixels (`SdfFrame.DisplayShare`, a turn
in `SdfGpuWorkBudget.Takes`); a residency nothing read last frame takes
`SdfGpuWorkBudget.LeastWeight`. While a displayed camera has a cell awaiting its first publication at every
level covering it (`SdfMeshIrradiance.OwesFirstLight`, `first-light-owed=` on
the `[sdf.mesh-gi]` line), the probe service's jobs are owed work: they take
the owed allowance an arrival's bake work takes and the coordinator cuts them to it.
A glass's world measures only the levels its frame reads
(`SdfFrame.IndirectLevels`, from the presenting world's `render.nested`
`indirectLevels`; `measured-from=` on the `[sdf.mesh-gi]` line names the
finest): a finer level keeps its slots but is never listed, refilled or
published, the relight reads it at zero spacing, and a level the frame comes to
read again is refilled and republished whole.

| Part | Owner |
|---|---|
| Static scene and ray visibility | `SdfMeshIrradianceScene` |
| Volume coordination, CPU reference and bounce lookup | `SdfMeshIrradiance` |
| Device trace, hit cache, relight, selection and camera sample (`sdf-probe-camera-sample`) | `SdfMeshProbeGpuWork` |
| Probe record and generated shader constants | `SdfMeshIrradianceProbe`, `SdfIsaHlsl.DeclareRender` |
| Pixel gather, indirect light, reflections and traced-light visibility | `shade/sdf-mesh-irradiance.hlsli` |

- The scene hierarchy fills its packed seven-primitive leaves before adding
  another pair of boxes. Triangle tests keep their original precision. A
  geometry's nodes are 16 bytes (`PackedNode`): each bound is a 16-bit step
  count of its braid's frame (`BraidFrame`, the braid root's box), rounded
  outward by the one encoder, and `sdfProbePackedSlab` decodes it with the
  CPU's float expression, so both walks read one conservative box. The top
  level keeps float nodes. An entry names its braid's frame beside its node.
  Compare `puck mesh scene`'s hits, lit hits and mean distance after changing its
  storage or traversal, and walk the settled heap to measure retained arrays;
  working set includes temporary build storage and the mesh arrays as well.
- Keep `TryIncoming` and `sdfMeshProbesAt`/`sdfMeshIrradianceAt` together. A sky
  fallback in the CPU read feeds later bounce sweeps even if the final pixel
  read rejects it.
- Scene readiness is `SdfMeshPathBake.IrradiancePending`, not the whole bake's
  `Pending`: only opaque static groups enter the scene. An animated rebake,
  glass or a diagnostic slice must not postpone its first measurement or a
  refresh. A frame without lighting convergence builds a scene whenever what it
  holds for the static draws changed, paced by the trace (`ScenePendingDue`: no
  build running, the installed scene's traces paid or as many traced since it was
  installed as the windows hold, at least `PendingSceneInterval` since the last
  build began). The pacing holds only while the installed scene can be traced: a
  scene names the meshes it traces, a group that traces the tier it draws leaves
  the region when its view retiers it, and no query of that scene binds again
  (`SdfWorldTables.TryProbeScene`), so the probe service reports a scene that
  stayed unbound past its admission wait (`SdfMeshIrradiance.NoteScenePlacement`,
  counted as `sdf.mesh-gi.scene-unplaced`) and the next build is due at once. A
  volume whose `gpu-jobs` counts stand still across two readings of
  `world.counters sdf.mesh-gi` while `gpu-cancelled` rises has stopped; before
  this door it stopped for good, and every view it lit then read
  `camera=none wait=unpublished` in `world.exposure` and metered and fogged as
  open sky. While opaque static groups are still pending it builds from
  those landed once one has (an empty scene would measure open sky where walls have
  yet to land), so the volume and the camera sample answer during a cold bake
  instead of after it. Waiting for the whole bake left every view
  `meter=none source=held` and every shaded face black for the ten minutes of a
  cold debug-world bake. A lockstep frame still waits for the whole bake.
- The scene holds each static placement's trace mesh, not the tier its view
  draws (`SdfMeshDraw.Trace`, from `SdfMeshPathBake`'s `Group.Trace` through the
  dresser): its bake group's floor, which the plan alone chooses, so a view's
  retier, the floor-to-first-detail swap and the budget's bias leave the scene
  standing. The key and the snapshot read `TraceDraws`, which takes a traced
  floor's pieces once a placement, at its first piece (`SdfMeshDraw.Piece`). A
  kept floor is traced until the trace judge (`SdfMeshTraceJudge`, on one pool
  thread from `SdfMeshPathBake.JudgeFloors`) holds it to the group's first finer
  product and declines it: every witness of each mesh must lie within
  `SdfMeshTraceJudge.Tolerance` (a quarter of the finest probe spacing) of the
  other, which catches a part the floor lost and a hole it closed or two surfaces
  it joined at that scale. A declined floor's group traces what it draws, which
  moves with the view again, and so does a group drawing a stand-in of another
  shape (an edit before its floor lands). `world.residency`'s floor line counts
  `trace-floor`, `trace-drawn`, `trace-admitted`, `trace-declined` and
  `trace-judging`, and each `[sdf.mesh-gi] scene` line its `floors`, the boxes the
  change named (`changed`, `all` for a change of every probe) and `held`, the
  seconds the built scene waited for a trace unit. The diagnostics measure the
  drawn meshes: `DiagnosticScene` returns the trace scene only where it holds
  them, and otherwise builds a scene of the drawn static draws on the pool.
- A scene built while the worker runs a listing or a batch (a trace unit,
  `BeginUnit`/`EndUnit`) waits in `m_pendingInstall` and is installed (`Install`,
  the one place the trace scene changes) when the unit ends. The batch lands with
  the geometry it measured, its queued GPU jobs are never cancelled for the
  scene, and the next listing decides from the change what traces again.
  `world.wait bakes` still waits for all geometry; an initial
  `world.exposure` reading with `meter=none` is not a backend-parity result.
- The volume has three levels (`SdfMeshIrradianceProbe.Levels`), a table per
  tier (`SdfMeshIrradiance.LevelsOf`, rows of `SdfMeshIrradianceLevel`: a
  spacing per axis and a window's dims): the tier's window, a storey level of
  4×2×4 m cells over 32×24×32 and a 32×12×32 window of 32 m cells, their slots
  after the finer levels' in one table, each described by a
  `meshIrradianceLevels` row (first cell, packed dims, ten bits each) and a
  `meshIrradianceSpacings` row (xyz spacing, zero until the level first
  publishes). Each level publishes
  as soon as its first slots land. Slots carry all three signed world-cell coordinates. Every rule that sizes
  by spacing takes the vector: `Lattice`, `Beyond` and
  `sdfMeshIrradianceBeyond` divide per axis, `SurfaceReachOf` is 1.5 cell
  diagonals, `Place` searches a cell whose half extent is per axis.
  A receiver's stages run finest first (`Select`, `sdfMeshProbesAt`): each finer
  level whose boundary probes' surface maps reach it past their window
  (`SdfMeshIrradiance.SurfaceReachOf`), then the level whose window holds it
  (the coarsest past every window) bounded, then available coarser levels for any missing corners, the chosen probes unbounded
  (`SdfMeshProbeDepth.Visibility(bounded: false)`: a miss no longer rejects a
  receiver past its reach, but a measured hit still blocks), then the finest
  level's boundary probes unbounded. The first stage that answers is chosen in
  its share: its weight over the same cage's front weight before visibility
  (trilinear × the facing fade without the behind floor, over every present
  probe, invalid ones included), clamped to one, and for a finer level past its
  window times its reach share (`ReachShareOf`, `sdfMeshIrradianceReachShare`):
  whole up to `SurfaceReachFadeStart` (half) of its reach, smoothstep to none at
  the reach, so the remainder takes over across a band instead of the one-row
  sawtooth a hard cut at `SurfaceReachOf` drew along walls
  (`TheFinestLevelHandsAReceiverPastItsWindowOverAcrossItsReach`). The rest comes from the next
  stage over another cage, normalized to the rest; a later stage of the chosen
  level reads the same probes and is skipped, so every receiver inside the
  finest window keeps one gather. Where no remainder answers, the chosen stage
  is normalized to the whole. The receiver reads sixteen slots
  (`SdfMeshIrradiance.GatherSlots`: the chosen cage, then the remainder's),
  pre-scaled so they sum to one; a traced static light's visibility is the
  weight of the lit slots of bounded stages. A shadowing directional (its
  `Shadows` flag) has a bit too, the probe's own ray toward it at the hits' reach,
  marked on every relight (`Relight`, a reused local part included, since a moving
  sun moves it): `sdfLightResponse` reads it wherever no cascade holds the point
  (`sdfLightVisibility`): past the cascades, blended across the band at their
  edge by the cascades' coverage, on glass, and in a view that draws none
  (`SdfShadeSurface.cascaded`: `meshShadowCount` zero, or soft shadows disabled,
  as `world.shadows off` and a nested view whose `render.nested` row drops its
  shadows are). The gather device law compares the sun's visibility on both backends. `world.probe` prints `level=`,
  `measured=`, `share=`, `remainder-level=` and `remainder-measured=`, and the
  remainder's eight corners after the chosen eight. An isotropic 8 m level could
  not resolve rooms a few metres tall: it had a probe plane in every other
  4.5 m storey, so the storeys between read one corner across a slab
  normalized to the whole. At the High tier the finest window about the middle
  of the gallery hall ends just short of its west wall (`body.pose 31.25 4.57
  28.52 273`, `world.indirect high`). A black or blown far wall is a level
  choice, which `world.probe` names, not a GPU/CPU disagreement. Never let a
  coarser level answer inside a finer window: at 25 m a 32 m probe's angular
  tap is metres wide, its patch test cannot resolve a thin wall the fine probe
  measured, and the wall law reads visibility 1 through it. A receiver with no
  answering probe never reads black: the extended stages answer far gallery walls
  and outdoor shaded faces past a window, and a receiver no stage answers reads
  the camera sample's light (`sdfMeshAnswers`, below).
  `SdfMeshIrradianceGatherDeviceLawTests` runs both gathers on one published
  volume and requires the same sixteen slots, weights, share and measured flags
  on both backends; `SdfIrradianceFarFieldLawTests` holds the four-storey
  hall's segment-test counts.
- Each level's window centres on the box of the cameras of every view the
  residency renders when the box fits in the window's middle, and on the first
  view's alone when it does not (`WindowLow`). For the finest level the first
  view's camera is taken a quarter of the window's horizontal extent ahead of
  it along its horizontal forward (`WindowAnchor`); the coarser levels' windows
  already reach past the finest one's ahead. Centred on the camera, the Medium window ended 32 m ahead, and a
  view down level 1's hall from its west end read the far ceiling and floor from
  the storey level, whose 4 m probes 1.75 m under the ceiling see it past the
  hanging strips at grazing angles: jagged dark streaks beside each strip, and a
  floor 2 to 3 times too bright under the lamps. The first camera itself stays
  in the middle too: the window keeps its place only while the camera, its
  anchor and the views that fit all stand in the middle, and a recentred window
  shifts as little as puts them all there (`WindowLow`, `Centre`). Turning in
  place moves only the anchor, so the window recentres only as the anchor leaves
  its middle (about every third of a turn); walking backward recentres before
  the camera nears the back face (`TheFinestWindowKeepsItsCameraInItsMiddle`).
- A cold bake with `world.wait bakes` still pending, `sdf.mesh-gi.scenes=0`,
  and skipped `sdf.world$mask`/`sdf.world$bake` work is not by itself a stall.
  Read the wait's bake description twice: its meshes, pending groups,
  dispatches and samples distinguish progress from a stopped scheduler.
  A cold bake whose draw count keeps rising without finishing can be starved
  by simulation catch-up: `host.frames` shows several catch-up steps a frame,
  and `world.rate pause` on the boot instance restores frame time and bake
  progress. Pause only a
  diagnostic run, never the owner's play session, and disclose that change
  when comparing times. A nested world's `[sdf.mesh-gi] done` does not certify
  the gallery: check the main residency's counter and meter too.
  The scheduler's separate saved-pose/input-capacity defect has a focused
  boundary test; it is not the established cause of this slow gallery boot.
  See [mesh baking](mesh-bake.md#groups-poses-and-materials).
- A probe's geometry is one hit buffer (`SdfMeshProbeDepth.TraceHits`): one
  closest-hit ray per 12×12 octahedral texel at full reach, each hit an FP32
  distance (negative for a back face, infinity for a miss), its material and its
  normal's two signed octahedral bytes. Everything geometric derives from it:
  the six sky shares (misses, weighted by each texel's solid angle and cosine,
  `SdfMeshProbeDepth.RayWeights`), the inside share (back faces), and the
  surface map views test receivers against (`SdfMeshProbeDepth.Surfaces`): the
  hits within `1.5 * sqrt(3) * spacing + NormalBias`, FP16 distance beside the
  normal bytes, a negative distance marking a miss within that reach. Receivers
  beyond that measured support receive nothing. There is no second ray set. The
  hits are traced once per geometry (a scene build, a layout or reach change, or
  a cell new to a window) and never for a light change.
- A probe's light is a relight of its hits (`Relight`, `Shade`): the radiance
  cube, the sky-light cube and the traced-light bits, shaded under the current
  lighting. Every texel whose ray missed carries the sky's mean radiance over
  that texel's solid angle (`SdfMeshProbeDepth.SkyRadiance`, 4×4 samples of the
  lighting capture's sky map, the sky gain applied; the relight's
  `SdfMeshProbeRelight.SkyRow` table on the GPU) into the sky-light cube with
  the same cosine weights as a hit, so the indirect light a receiver reads
  (`sdfMeshIndirect`, `TryIncoming`) is the two cubes summed. The sky shares stay
  geometric and weigh only the reflected environment and the meter's open share.
  Never multiply a share by the hemisphere's SH irradiance for diffuse light:
  the sky's radiance and its occlusion are correlated (the horizon is bright,
  the ground below it is geometry, a window low in a wall sees the horizon), and
  the product read a north window's light at about half the path-traced value
  while reading the lawn through the same window exactly. The
  lighting version advances on a change of the directional or traced lights,
  the gains, the sources, the bounce switch, the scene's materials or the sky
  (the packed sky's key, then the sky texels themselves: `Lighting.SkyMatches`
  compares exactly what the relight and the meter read, so a kept capture never
  holds texels a replacement would change). `render.indirect.lightingGrid`
  authors direction steps in degrees and fractional radiance steps; zero is the
  neutral engine default. `SdfIndirectLightingGrid` snaps the directional records
  once for both the key and capture. The sky texels share a quantum per colour
  channel, anchored to the current channel peak's power-of-two range; tiny
  texels do not each trigger a new capture. These are functions of the
  current frame, never the last capture. Gridded lighting uses this policy in
  both modes. Asynchronous captures also observe the wall-clock capture interval.
  Converged sky comparison is exact, with or without a grid. Only continuous
  asynchronous skies retain `SkyTolerance` against the preceding capture, per
  texel and channel relative to that texel's own value, so a probe that sees
  the sky through a few rays still relights when those rays' sky changes.
  A relight's bounce reads the volume about each hit as it stands, so
  the bounce iteration visits probes with front-facing hits. A probe with only back faces and misses reads no neighbours. Another sweep follows while any probe of the last moved past
  `ConvergedShare` (plus `ConvergedFloor` nits) in any colour channel of any
  axis of either cube a relight reads (`Moves`: the radiance and the sky light,
  so an open probe whose sky light alone changed still owes the sweep its
  gatherers relight in), or was relit under a lighting since replaced; it stops only when a
  whole sweep under unchanged inputs moved nothing, or after `MaxSweeps` (an
  `[sdf.mesh-gi] unconverged` line). Convergence is never a probe's own: a
  probe that read zero before the light reached it is relit by the next sweep,
  and a geometry change wakes every probe. Never retire a probe on its own
  small change (the baffled-rooms and red-to-green laws in
  `SdfIrradianceRelightLawTests`). A switched-off lamp's bounce decays
  over the sweeps, under a thousandth of the lit value in the point-light law.
  `render.indirect.bounces` zero switches the bounce off; any other value
  switches it on.
- The fixed texel rays alias (a texel straddling a roof's edge reads all roof
  or all sky), so each cube also carries a radiance correction
  (`SdfMeshProbeRelight.HistoryLimit`, `CorrectionWord`): a sampled relight
  traces one R2-jittered ray in each texel of one parity-class quarter
  (`sdf-probe-radiance-rays.hlsli`, `SdfMeshProbeDepth.RadianceDirection`) and
  subtracts their centre light, and four times that over the axis totals
  estimates the cells' whole light less the fixed rays'. The cubes carry the
  samples summed over `HistoryLimit`, never their running mean
  (`SdfMeshProbeRelight.BlendOf`, `KeptShareOf`, `SampleShareOf`; the combine
  pass and `SdfMeshIrradiance.Correct`): one sample is tens of percent of a
  cube wherever a texel straddles a shadow or an edge, and each probe draws its
  own, so a young history carried at full weight would differ from cell to cell
  by that much. A full history weighs its mean, each later sample replacing one
  share. A trace, a drain's first pass and a lighting jump clear the
  correction (`ProbeData.ClearsCorrection`, `ClearCorrectionFlag`). The bounce's
  relights under one lighting hold it, convergence reads the cubes without it,
  and a relight samples only in a history fill or as its first under a lighting
  the clock moved, so under a running clock histories fill one sample a
  lighting step and every retrace starts one at zero.
- The worker returns, never spins: when the budget leaves a probe's trace
  unfunded it waits for the next grant, and a lighting-converged frame asks it to yield
  at its next batch and its drain takes over its work (`m_yield`, `AwaitYield`, the spent-budget law).
  One worker task runs at a time, the drain included, so the worker's scratch
  (`m_candidates`, the batches' `BatchState`, the GPU arrays) has one owner. The
  hit block is rented for one batch and returned when it ends (`EndBatch`), and
  the answers' arrays are given back as the worker leaves a listing or a drain
  pass (`FinishAhead`), so a volume whose lighting has settled holds none of them.
- A relight batch that traces nothing lands after the worker has listed and
  submitted the next ones (`Batch` with `ahead`, `m_ahead`, `LandAhead`): up to
  `RelightsAhead` batches wait on the device while the worker builds the next,
  so the probe service's round trip overlaps theirs instead of pacing the
  relights one round trip apart. Each waiting batch owns its arrays
  (`BatchState`) and its unit until it lands; a batch that traces, a new
  listing, a pass's end and a scene waiting to install (`LandForInstall`) land
  every waiting batch first. On the device the coordinator's calls reach the
  queue in the order they began (`SdfMeshProbeGpuWork.Begin`), so a later batch's
  relights read the volume after the earlier batch's commit, and the bounce a
  probe reads does not depend on how many batches wait.
- The cube is two parts. The local part (the traced point and spot lights'
  bounce under their shadow rays, and the emitting patches' light at the
  probe's centre) is kept per probe with the lighting's local version, which
  advances only when those lights, the gains, the sources, the materials or the
  scene's emitting patches change; a relight under a moving sun reuses it
  and traces no shadow ray toward a point light. The directional lights and the
  bounce are shaded every relight. A probe rebased across a scene change (its
  hits kept) keeps its local part too unless a change since its relight reaches
  one of its point-light shadow segments or the segment from its centre to an
  emitting patch in range (`ReusesLocal`, the one rule for the CPU
  and the GPU relight): every hit lies within the probe's recorded reach of its
  origin (`ProbeData.Reach`), so a light's segments lie in the box about that
  sphere's part inside the light's range, the light and the origin, which is
  tested against the changes (`MeetsChange`). `sdf.mesh-gi.local-kept` counts the
  relights that kept it across a change. `world.probe`'s volume line prints
  `lighting-version`, `local-version` and `emitters=` (the patches the lighting
  holds over those the scene gathered).
- Emission enters the volume sampled, never met. A probe's 144 rays each span
  about 0.09 sr, and a holiday bulb a metre off spans a sixth of that, so a ray
  meeting an emitter counts it at random, and a floor traced in a group's place
  need not keep its surface or its material at all. So a hit adds no emission
  (`Shade`, `sdfProbeShade`); instead the scene build gathers every traced
  triangle of an emitting material (`SdfMeshIrradianceScene.Emits`: a positive
  emissive no lane drives and no emitter face lights with, since a face's
  material lights through the screen-light walk) into patches per draw, material and cell
  (`SdfMeshIrradianceScene.Emitters`, `EmitterCell`, at most
  `EmitterCellsPerAxis` cells along a draw's emissive span), each its
  area-weighted centroid, its area and its area-weighted normal sum, and a
  lighting capture prices them (`Lighting.Emitters`: the material's albedo ×
  emissive × bleed × the emission gain, in nits, and a range sized as a point
  light's at the world's brightest exposure). Every relight adds each patch in
  range that its centre sees (`ReachesLight`/`probeClear` toward it, so the
  solid holding it never hides it) to the local cube as a Lambertian face of the
  area it shows toward the centre (`SdfMeshEmitter.ProjectedArea`: the flat part
  projected plus a quarter of what its normals cancel, a bulb's quarter area),
  `E = L·P·cos / (d² + P/π)` windowed at its range, as a screen's face lights
  (`AddEmitters`, `sdfProbeEmitters`, shared by the relight and the camera
  sample); the bounce of that light reaches other probes through the probes
  about their hits. An opening (a window or portal, `SdfScreenFace.Opening`)
  lights only this way: it is no face light, and each bound, uncarried opening is
  one more patch (`SdfWorldTables.OpeningLights`), whose radiance is its
  picture's mean read back from the screens' reduction
  (`SdfSkyEnvironmentRecorder`'s `screen-means` copy), snapped on the
  `openings` grid and times the screens gain under the screens source
  (`SdfMeshIrradiance.OpeningEmitters`). Its patches join the local key, so a
  picture whose mean crosses a grid line relights the probes it reaches without
  starting an epoch. The rows carry the patches after the lights
  (`SdfMeshProbeRelight.EmitterRows`, their count in the epoch row's fourth
  lane), and `RelightRays` prices one ray a patch in range. A group whose
  shapes emit traces what it draws, never its floor, so its patches are its
  drawn surface: the residency hands its bake the volume's test
  (`SdfMeshPathBake.Emitting`), which the bake asks against the held program
  each time it chooses a group's trace, so an emissive edit that keeps the
  group reaches it. The bake only calls the test, so editing `Emits` or the
  appearance moves no bake identity (`SdfMeshBakeClosureLawTests`). What the volume
  still leaves dark is in
  [open items](../../../../docs/plans/open-items.md#debug-tools) under
  "Emitters at night".
- A scene build records a box hierarchy over the world boxes of the static
  draws it added or removed (`ChangedBoxes`, `ChangeTree`, built with the scene's
  own `SdfMeshIrradianceScene.Hierarchy` and laid out depth first with escape
  indices, so a walk needs no stack). A probe traced against an earlier geometry
  is retraced only when one overlaps its placement region (the cell ± 1.5
  spacings and the clearance) or meets one of its rays before the hit the ray
  recorded (`Affected`, with a millimetre margin so a hit on the draw's own face
  counts); every other probe keeps its hits and is relit. The walk skips a
  subtree that neither overlaps the placement region nor comes within the
  probe's farthest ray (`ProbeData.Reach`), so a wave of thousands of swaps retraces
  only the probes its draws reach. Past `MaxChangeLeaves` a change's subtrees
  below `CutDepth` stand as leaves of their bounds, which name more probes but
  never fewer. A layout or reach change, a draw with no box, or a probe older
  than the last `MaxChanges` changes retraces.
- A probe whose published slot still belongs to it can reuse its hits immediately
  when geometry stands or all changes miss its reach. A change at its placement
  requires a trace. Only the remaining probes reach `SdfMeshProbeGpuWork.Select`.
  Each workgroup tests one probe's rays in parallel against the changed boxes in
  `SdfMeshIrradiance.SelectionRows`. The service drops queued selection and relight
  jobs when their scene or destination window expires.
  `most-job` prints a selection's `changes`, `change-nodes` and `tests`.
- Four reflected angular taps reconstruct local surface patches from first-hit
  positions and signed octahedral normal bytes. Join taps only when their normals
  agree and the symmetric point/normal residual is within `DepthSurfaceJoinGap`:
  opposite faces and separate parallel walls stay separate. Interpolate a patch's
  positions/normals before testing the signed receiver gap; extending each tangent
  plane separately shadowed visible curved receivers (the sphere law is red at
  visibility zero on that implementation). A sparsely sampled curved surface
  also needs its normal gradient. During the first sweep, fit curvature from
  compatible points/normals in each texel's reflected 3×3 angular neighbourhood
  and store one FP16 value per texel; an unsupported neighbourhood stores NaN.
  The gather interpolates compatible local quadratic coefficients and intersects their entering root along
  the receiver ray. Testing only a tangent/chord plane returned 0.574 visibility
  for an exact-segment-visible receiver in the small-curve witness. An unsupported
  tap casts no blocker; a distinct local hit supports the normal-gradient fit.
  At the finest level, once a tap blocks the receiver, a tap whose ray (at its hit,
  or at the receiver's distance for a miss or a farther hit) still stands on the
  probe's side of that blocker's tangent plane, or on it within
  `DepthSurfaceJoinGap`, carries no evidence and leaves the coverage in the measure
  the blocker closes the receiver (`SdfMeshProbeDepth.Unresolved`, the second loop
  of `sdfMeshProbeDepthVisibility`): it never got past the blocker. A ray that
  crossed the blocker's plane clear keeps its weight, so a receiver still eases
  over a texel past a finite block's edge. Counted as clear, an outdoor probe's
  ground taps in front of a wall's base, and its taps running clear past the end
  of a wall it sees at grazing, light the inside of the wall's foot and of a room's
  corner with sky: at Medium, a fifth of the gather of Wonderland's floor along its
  north wall and a quarter of its west wall's beside the north-west corner. The
  coarser levels close walls on sheets instead; there the rule would close the far
  slope of a hill their metres-wide taps see past its bulge
  (`TheCoarsestLevelKeepsACurvedSurfaceItSeesLit`).
  Curvature zero retains the exact plane intersection. The common-plane fast path
  reduces that same quadratic to one signed gap and reuses the decoded normal,
  avoiding four general fits in CPU bounce reads and pixels. Fade a patch over
  `DepthSurfaceFade` (2 cm, less than normal bias), then combine its blocked angular coverage.
  The flat-surface law also rejects radial-distance interpolation: it returned
  48% visibility for a coplanar receiver at radius 1.2 m and angle 89 degrees.
  No radial moments or squared-distance field remain. Misses supply no blocker.
  Blocked taps close by one rule a level (`SdfMeshProbeCoverage.Visibility`,
  `sdfMeshProbeCoverageVisibility`). At a coarser level the taps on solids close
  from half to three-quarter support, so a metres-wide minority hit cannot extend
  a finite block over the footprint, times the taps on sheets from zero to an
  eighth. At the finest level the taps on solids close smoothly over their whole
  share (`DepthFinestCoverageStart`, `DepthFinestCoverageScale`), so a probe's
  weight changes across a texel as the receiver passes a furnishing's edge. The
  finest probes stand among a room's furnishings (level 1's 2 m lattice puts a
  plane 0.45 m over the floor, below the gallery's plinth tops); the majority
  ramp, closing over a quarter texel, turned each such probe's view past a
  plinth into a hard-edged wedge across the floor and the faces beside it,
  wherever that probe's light differed from its neighbours' (the floor under a
  strip reads 1.6 times the floor between strips, as a line source's cosine law
  predicts). The residue is a soft wedge where a probe stands just behind a
  furnishing's edge (`world.probe` names it with `reference-clear=0`): a point
  probe there is truly blocked, and only a probe of finite extent (a penumbra
  over its cell) would blend it out. A coarse level's
  trace (`SdfMeshIrradianceLevel.Sheets`) marks a hit a sheet in the low bit of
  its texel's curvature half (`SdfMeshProbeDepth.Surfaces`; every reader masks
  it off before decoding the curvature) when the scene holds another surface
  within 0.45 × `DepthSheetThickness` (2 m) of the point half that thickness
  behind the hit: a slab, a wall or a slab's edge. A hill's near bulge reads only
  its own surface there. Each measured case decided the rule: the conservative
  ramp on every 32 m tap closed 254 of 1,439 exact-clear corners on the CPU test
  hills (`TheCoarsestLevelKeepsACurvedSurfaceItSeesLit`), the tolerant one let 238
  answering 32 m corners light the four-storey hall through slabs
  (`ACoarseProbeAnswersNoReceiverAcrossASlabOrAWall`, `far-exact-blocked`); the
  sheet rule leaves 6 and 18. A thickness measured along the normal alone read a
  slab's edge 12.6 m thick and left 126 of those leaks. The finest level marks no
  sheets: marking them closed a receiver beside a 0.15 m hanging panel
  (`AFiniteBlockerShadowsItsOwnDirectionsAndAWallStopsTheFarProbe`).
  `ASurfaceMapMarksASlabASheetAndAHillsNearSideASolid` checks the marks.
  `Affected` extends each ray by the sheet thickness, so a change behind a hit
  retraces the probe. Tests remain confined to these four
  angular taps: no 26-ray whole-sphere planes, neighbour separation, suspect sets
  or cross-probe vetoes return. Keep `SdfMeshProbeDepth.Visibility` and
  `sdfMeshProbeDepthVisibility` together, including signed normal decoding,
  seam reflection, patch compatibility, gaps and coverage. Projection/addressing
  reuse `SdfOctahedral` / `field/sdf-octahedral.hlsli`.
- Gather weight is the cell's trilinear share times
  `max(smoothstep(0, |spacing * normal| / 2, dot(normal, probe - receiver)), BehindShare)` times depth visibility.
  This continuous positive-hemisphere weight turns down probes behind a surface
  without switching the whole gather between front and back sets. It also
  prevents grazing depth uncertainty behind a thin wall from admitting a bright
  exterior probe. The floor (`SdfMeshIrradianceProbe.BehindShare`) applies at
  the finest level alone, whose depth test resolves the receiver's own surface;
  a coarser probe behind the receiver's plane is as likely beyond the receiver's
  own wall, and the gather's normalisation would let one such probe light the
  whole receiver with the outdoors. The floor keeps a
  receiver whose every visible probe lies behind its plane from reading black:
  a downward rim at the ground (a root, a shrub's underside, a fern's base) has
  only the ground-hidden probes below in front of it, and without the floor both
  gather passes summed to zero. `world.probe x y z 0 -1 0` just above the ground
  reads `answering=0` when that regresses.
  Squared angular cosines gave probes relocated close to a floor a strong pole
  directly above each lattice centre; the distance fade removes those repeated
  floor spots without changing the stored lighting. Past the boundary, blend
  this distance fade toward one over the first cell outside, as below. The CPU
  bounce read and pixel read use the same rule, without squaring the final weight.
- At the volume boundary clamp the lookup, then test the actual receiver,
  pushed `NormalBias` (0.05 m) along its normal, against depth. Never bias by
  spacing or test the clamped position: either can carry a receiver through a
  thin wall. An unwritten or invalid probe contributes nothing. A depth miss has
  finite reach in the measured read; the extended read (above) drops only that
  bound.
- Past the boundary the facing term eases to one over the first cell outside
  (`outside` in `sdfMeshProbesAt` and `Gather`). Every boundary probe lies on the
  window's side of such a receiver, so the hemisphere weight would light only
  the normals turned toward the window: a body or surface out there reads half
  dark, split at the plane that faces the window. Reproduce a boundary finding by posing beyond the coarsest window during motion.
  This easing applies only past the coarsest window, the one level a receiver
  outside reads; inside it the coarser levels supply far-field coverage, and the
  extended read lights a receiver past every probe's reach.
- Read `world.probe <x> <y> <z> [<nx> <ny> <nz>]` for each corner's origin,
  offset, back-face share, validity, sweeps, cubes and weight terms.
  Each valid corner also reports an exact mesh-segment `reference-clear` check,
  for diagnosing depth sampling separately from the lighting stored in its cube.
  This reference never changes the gather. A changing trace or pending publication reports `unsettled`, with both the
  published GPU window and live CPU window, rather than reporting the replacement
  cache as the rendered volume. Take lighting-finding captures only after bakes
  and irradiance settle; lockstep drains the window before rendering.
- Judge a visibility change at the `finding-sphere-step` and `gather-*` tour
  stops in `indirect` and lit views on both backends. Use the same fixed camera;
  a chase view without recentering can face the opposite way after teleporting.
  Include the boardroom's far doorway, stairwell flight B and teal roof/floor.
  Compare the settled GPU volume, exposure and frame time as well as pixels.
  Settlement means the configured sweeps finished, not global convergence of
  every cached cell. Match the visit order and record the published window:
  completed cells retain their measurements when a move adds new cells, and
  bounce reads use the current cache clamped to that window. A full tour and a
  direct teleport need not have the same bounce history.
  Match the executed camera commands too: replacing an unanswered input recenter
  with `view.recenter 1` resets the authored orbit/boom and can reverse a chase
  view. Recapture the baseline with the same measured commands before attributing
  those image differences to lighting. Explicit camera eyes/targets avoid this.
- The camera sample (`SdfMeshIrradiance.TrySampleCamera`) checks each probe's visibility from the
  camera through the existing scene. A plain trilinear interpolation reads the room across
  a thin partition when the camera approaches it.
- When none of the eight probes answers, the sample traces a hit buffer at the
  camera with the same rays as a lattice probe and relights it with the same
  materials, shadow tests and bounce cache. A hit no probe answers then reflects
  the sample's own light about its normal, iterated
  `SdfMeshIrradianceProbe.CameraSampleClosurePasses` times
  (`SdfMeshIrradiance.CloseCameraSample`, the closure in
  `sdf-probe-camera-sample-stage.hlsli`): the sample stands for every surface no
  probe answers, so its own unanswered hits read it as those surfaces do. An
  emissive strip reaches a wall only by bounce, so an unclosed sample of a room
  the volume has not measured holds its walls near black beside a doorway's
  sunlit ground at full strength, and every unanswered surface in the room takes
  the doorway's colour (the gallery hall from its lobby reads olive). A small enclosure may contain no
  lattice centre; searching farther or holding the previous room's exposure
  cannot measure its light. The hits are cached by camera cell and geometry,
  with at most one slot per view, and relit when the lighting version changes
  or the volume settles. Looking around reweights that measurement; moving
  within its cell reuses it only when the scene sees the camera from the
  sample's actual origin. A blocked segment requires a fresh measurement, even
  within one cell. `world.counters sdf.mesh-gi` counts `camera-traces` and
  `camera-relights`; a moving sun adds relights, never traces.
  At a camera cut the sample reads `fresh`: a sample is reused only from the very
  position, so the sample after a teleport depends on where the camera stands,
  not where it stood. `SdfViewExposures` keeps a cut owed until a sample
  arrives; meanwhile the last sample's light and `airLight` hold, as the exposure
  holds its EV, and the arrival eases from them at the exposure's rate
  (`SdfViewExposures.SampleCamera`). On a device a view that holds a sample is
  answered only by the device (`TrySampleCamera`'s `holding`): the frame
  thread's trace reads none of the device's bounce, so a cut never shows it
  in place of the light the device then gives. The runtime samples on the GPU
  asynchronously (`ScheduleGpuCameraSamples`, at most every `LightingInterval`, at once
  after a cut): each view reads its own latest row wherever its camera now
  stands, so a moving camera stays `probes` or `camera-trace`, never `held`; a
  `fresh` read answers only from a row asked after the view's cut revision.
  The device meters only once it holds the volume's scene, which uploads after the
  scene is built and shares the background upload budget with the mesh region's
  landing (a large world's scene is hundreds of megabytes), so it answers seconds
  into a boot. Until the device first answers, and for a view with no sample of its
  own, `TrySampleCamera` takes the CPU trace above on the built scene
  (`TryTraceCamera`), so a view's open sky is known from the build on. A view's air
  never assumes the open sky: before its first sample, `airLight` is zero and the
  fog and haze in-scatter no sky. In a
  closed hall the noon sky's in-scatter over a few tens of metres of thin haze
  outweighs every surface the hall lights, so an assumed open sky would wash the
  whole view out. Surfaces no probe
  answers read the open sky only before a view's first sample ever: a closed room then
  lights as daylight, the image meter settles near EV 13 instead of 7, and a 150-nit
  display reads black beside the walls. A screen that reads black only early in a boot
  is this, never its source: check `world.exposure`'s `camera=`.
  This camera sample never writes the volume or relaxes surface visibility.
  If the scene is unavailable or the camera is inside opaque geometry, retain
  the previous sample's light, and its sky visibility within the same shot. `world.exposure` names the sample's source as
  `camera=probes`, `camera-trace`, `held` or `none`, and for `held` or `none` what it
  waits for (`wait=`, `SdfMeshIrradiance.CameraSampleWait`: `scene-build`, `scene`,
  `scene-upload`, `unpublished`, `camera-sample`, `unasked`, `cut`).
- A settled frame with no opaque static draws installs an empty scene and
  retraces its probes against open space. Empty is known geometry, distinct from
  a scene not built yet; removing the last draw must discard its occlusion and
  bounce light, even when dynamic or glass draws remain.
- A geometry or lighting change never clears the cache, and no landed batch is
  thrown away for a lighting change: a batch takes the latest lighting and
  lands whatever version it relit under. The worker (`Work`) lists the windows'
  probes that lack a trace against the current geometry (finest level and
  nearest first), then those whose lighting is stale or whose bounce has not
  converged (oldest lighting first), and works through the list a batch at a
  time while the budget (`render.indirect.budget` or the running quality table's `indirectBudget`, `SdfIndirectBudget`), a count a presented frame
  (never a rate of wall time, so a slow frame owes no more), grants relights and traces. `ChangeOf` compares each probe's last sampled
  directional lights and open sky-ray groups with the new capture. Small changes
  within the authored angular and radiance grid can wait for their cell phase
  within the level's age bound. An angular change spanning more than one cell
  at the probe's recorded reach makes it eligible under the existing cadence.
  This bounds input displacement. Check shadow crossings on the moving-day
  route. The GPU receives only cells with light, geometry or publication work.
  Under overload the lighting ages. Each cycle's start records the window's age (median and oldest,
  `world.budget` and `Describe`); a level past its scaled age bound counts
  `behind` and prints `[sdf.mesh-gi] behind` (at most every ten seconds) with
  that level, its bound and the relit and needed rates. A re-traced probe keeps drawing its previous
  measurement until its trace lands. Clear the CPU cache and staging volume
  only when the layout changes. On a window move, publish its new coordinates and copy each completed slot. A wrong cell contributes no weight. The gather tries coarser measured corners for the missing share, so the views read a moved window before the worker relights its entering cells ([illumination](../../../../docs/plans/illumination.md#after-the-gpu-trace) owes the published table that ends it). On a cut, a view holds its last camera sample until the GPU sample of the cut lands, and `SdfViewExposures` eases from it to the destination. The volume
  measures at every tier: Off measures the Medium layout and applies none of its
  light (`SdfFrameBlock`'s `indirectApply` intensity zero, which also brings in
  the authored fill), while its probes keep occluding the traced lights, the
  reflected sky and, with no cascade, the sun. Without the volume nothing occludes
  any of those indoors. A surface no
  published probe answers (`sdfMeshAnswers` in `shade/sdf-light.hlsli`: every
  surface before the first publication, and surfaces past every published probe
  after a camera cut until the moved windows land) is lit by the volume's camera
  sample as one probe. Its diffuse light is the sample's
  six-axis RGB light (`meterLight`, `SdfViewExposures.LightOf`: the radiance and
  sky-light cubes summed, its open rays carrying the sky's own radiance as a
  probe's do) read about the normal by the probe cube's rule (`sdfMeshCubeFace`);
  its reflection is the environment over the share it sees open (`airLight`)
  and the mean luminance of its six axes (grey) over the rest; its traced
  lights go unoccluded. No diffuse reader multiplies a share by the sky's SH, so a cold room reads as the
  sample measured it, never white and blue-washed under the unoccluded sky. `world.indirect high` (or back to medium) resets the layout,
  which reproduces the unpublished state on a warm boot. Before the sample's first reading `meterLight` reads W zero,
  so the first frames of a boot light unanswered surfaces by the open sky, diffuse and reflection alike
  (`sdfMeshReflectionUnansweredShare`), while `airLight` reads zero and the air takes no sky.
  Only pixel passes read it; a relight never does. `world.probe` answers `unsettled` only while geometry is owed (a scene
  build, a trace, a refill, a traced probe not yet published); a relight in
  progress reads as `relighting=1` on its first line.
- A frame requesting `SdfFrame.ConvergesLighting` (`Drain`) starts bounce receivers from no bounce. It keeps an independent probe whose inputs still match exactly. Each later pass relights the bounce receivers from the preceding pass until a whole pass
  moves nothing past the bound or `MaxSweeps` passes, whenever its geometry, lighting, windows or layout
  differ from the last drain or asynchronous work relit since. Its light is a
  function of those alone, never of bounce asynchronous frames left; the law
  `AConvergedLightingFrameRendersTheWindowTracedToTheEnd` compares a fresh volume's
  words with a warmed one's. The scene build, the refill and the drain run on
  the pool, and the frame waits for each through the wait door (`HostWaits`)
  under one stall deadline, which the host loop's pump allowance clips to a
  slice: a frame whose work outlasts it returns `Settling`, its residency
  answers waiting with `SdfMeshIrradiance.Convergence` (the stage, and the
  drain's pass and probes), and the loop holds the tick. A GPU trace's worker is
  never waited for, since its jobs advance only as the frame pumps the
  residency's GPU work. A drain stops at its next batch once anything in
  `DrainKey` changes (`DrainStands`) and records nothing drained; the next
  drain's first pass relights from no bounce, so the stopped one leaves nothing
  in its light (`AConvergedLightingFrameDrainsAcrossIterationsAndDiscardsAPassWhoseLightingChanged`).
  A faulted scene build keeps the volume `Settling` and fails the next frame
  that resolves a scene (`RefreshScene`), as a faulted worker or meter fails
  `Stage`.
- A record is `SdfMeshIrradianceProbe.ProbeWords` words: the key, sky shares,
  radiance cube, origin and sky-light cube before
  `SdfMeshIrradianceProbe.DepthWord`, then the packed first-hit surface words and
  packed normal-gradient words; `world.budget` and `world.probe` print the
  table's bytes per tier. A probe's traced-light list is no part of its record:
  the feedback table holds every slot's list in a plane after the records
  (`SdfMeshIrradianceProbe.ListPlaneWord`, `TableWords`), which a batch's commit
  scatters, `ReadRecords` copies back and the CPU's `Lights` keep. The readers
  read occluded-light masks instead (`SdfMeshProbeLightMasks`, the World table
  `sdfMeshIrradianceLights`): each level keys a sorted table of every light a
  probe of its window can trace and a receiver it answers can be lit by
  (`SdfMeshIrradiance.LightTablesOf`), with a reverse map from light index to
  rank, and a slot's mask sets rank r's bit when the probe traced that light and
  found it occluded; an unkeyed or untraced light reads visible. A mask is read
  only under the map it was written with: a batch whose tables differ from the
  keyed ones uploads the keyed words and rebuilds every slot's mask from the list
  plane (`sdfProbeLightsKey`, `passes/sdf-probe-lights.hlsli`) in the commit's submission, before any later
  reader. A grown mask buffer is bound only when the job that keyed it
  completes; until then each commit writes its slots into the bound one too, and
  no background job is taken between that bind and its upload
  (`BindsBackgroundWork`), so a view never reads a mask keyed under another map
  than the records it reads. The GPU runtime releases its trace payload once the batch is relit.
  Its retained `LightBlock` holds only visibility metadata and captured input identity;
  previous light remains in the GPU hit cache. The CPU reference keeps complete blocks.
  `world.budget` reports actual CPU key/block bytes, the bounded query limit and the added device history.
  A level's cache holds its window grown by the
  window's band (`MarginOf`, dims/8 a side) on every side: when the window moves,
  the staging asks for that box (`ProbeCache.AskRetain`), and once the cache holds
  more probes than the box has cells (at Medium 92,800 probes over the three
  levels) the caches' upkeep publishes a compacted table of the cells inside it and
  moves the kept entries in, a bounded run of slots for each hold of the gate. `world.residency`'s `probe-cache-*` line reads it. A batch's
  retained blocks stay alive while any kept probe names them, so
  bytes per kept probe can exceed their nominal payload.
  The cache uses table-owned publication arenas, with no publication object per
  key. Retired values clear when unheld, on retirement or the next write or
  accounting visit after a held reader leaves; factory-created image buffers
  retain their images. The cache byte reading includes current table/arena
  machinery, every held retired value's blocks, and object/array headers. A
  replaced table belongs only to readers already using it and stays valid
  until those readers finish; it is outside the current cache-owned reading.
  The views read the probe service's feedback table itself, the one device copy
  of the volume: a publication (`SdfWorldTables.PublishMeshIrradiance`) binds
  it in the World set and moves the irradiance revision, and copies nothing.
  Every batch commit the service records into it hands it to the views' stages
  (`SdfWorldTables.TableReaders`), on the one queue the views use, so a view
  may read records committed a few frames before their publication; each slot
  carries its cell and the views reject another cell's, and a still view
  stands until a publication moves the revision its signature folds. Until the
  volume first publishes into a residency's tables, and while a relayout
  replaces the feedback, the World set binds the dummy buffer and the
  parameters are disabled (`SdfMeshIrradiance.Stage`). A retired feedback the
  World sets bind is unbound at the next preparation
  (`SdfWorldTables.SettleMeshIrradiance`) and disposed only after the upload
  carrying the unbinding (`RetireBackgroundResource`). A moved window
  publishes each completed slot. A device reattach brings new tables with no
  table: its new feedback is cleared on the device, old allocation tokens are forgotten,
  and each completed replacement batch publishes its measured slots. No host snapshot restores it.
  The lighting reserves its device storage before it allocates it
  (`SdfLightingHold`, under `SdfResidencySelector.LightingOwner`): the table,
  the hit, camera-sample and batch caches of the layout the frame asks for,
  and the trace words of the meshes the static draws name
  (`SdfMeshIrradianceScene.EstimateGpuWords`), sized at every staging, so the
  selector's elastic budget does not fall when the lighting first lights.
  `world.residency`'s `lighting reserved=` line and `host.memory families`'
  `reservation` rows read it.
  Feedback has no CPU shadow; hierarchy staging streams
  from the scene arrays with only a root-word shadow. Upload buffers shrink
  after small flushes. `world.residency` reports scene, hit-cache and feedback
  device/upload/shadow bytes separately. `trace-scene-cpu-array-bytes` counts
  actual hierarchy array payload, including retained geometry, excluding
  dictionaries, shared bake meshes and temporary build workspace.
  `world.probe` reports publication and CPU-volume bytes. These logical holdings
  overlap process/account/backend readings; never add those readings together.
  Publication binds the feedback; batch commits copy only their measured slots.
- Each published probe contains its own measured cubes, exactly as the CPU bounce
  read sees them. Sky, surface radiance and the surface map come from the same
  hits, so an opening cannot count as sky in one sample set and a bounced hit in
  another. Every probe uses the same octahedral texel directions, weighted by
  each texel's solid angle, at both tiers; cell-specific random rotations
  stamped spatial noise into homogeneous lighting. Sharing directions
  correlates sampling error without borrowing any neighbour's light. Camera
  samples use the same quadrature. Placement uses shared short rejection rays bounded to one spacing, never lighting reach.
- A probe stands in the open (`SdfMeshIrradiance.PlaceBatch`). A centre inside geometry
  or within `Clearance` (0.1 m) first tries the nearest surface's clear exit, then
  the cell's quarter-spacing lattice nearest-first. Every candidate must stand
  clear of all surfaces and pass the back-face validity test; a short 32-ray
  local rejection precedes a full radiance trace. The former openness score is
  deleted: it moved a probe one metre off a 10 cm slab, and neighbouring floor
  cells could choose different storeys. Increasing clearance did not fix the
  sparse-curve shadow. The thin-slab witness takes the nearest safe exit (0.175 m
  at Medium), rather than the openness winner.
  Later sweeps keep the first origin. Offset XYZ rides the record and every
  gather/meter read uses the relocated origin; trilinear share stays the cell's.
  A cell no surface reaches within its half diagonal is wholly inside or outside
  and tries no candidates. A cell no candidate frees remains invalid at its
  centre; the shader rejects its invalid flag. Narrow enclosures without any
  valid lattice centre meter by camera trace. The placement and thin-slab CPU
  witnesses cover face, pillar, buried and nearest-clear cases.
- Angular surface support and the radiance cubes are sampled spatial support, not
  exact receiver visibility. Inspect corners and openings with
  `world.debug-view indirect`, separately from `ao` and `shadow`, and compare
  final shading and `world.exposure`. Check an outdoor view and move across
  the volume boundary as well as examining stills inside it.

`SdfIrradiancePointLightLawTests` uses the two-room trace scene with a separating slab. A law makes
its volumes through `Volume()`, which disposes them when the law ends: a volume
subscribes to the shared memory account's trim event until `Dispose`, which
otherwise keeps every law's traced probes alive (the class reached 9 GB; disposed,
it peaks near 1.5 GB). The old
indirect canaries and comparison workloads under `experimental/` describe a
retired renderer and are not live verification scenes.

## What counts as a lighting change

A capture that replaces the one before it moves the lighting version, which owes
every probe whose inputs moved a relight, and under a converging frame (lockstep
stills, `world.wait bakes` under `world.lockstep on`) a drain that the frame
waits for. So a value counts as a lighting change only when two things hold: the
relight reads it, and it moved past the bound authored for it.

- **The key is the relight's own inputs.** `RefreshLighting` keys each
  directional light by `RelitDirectional`: its unit direction, colour, weight,
  bounce and whether it casts. That is the record the capture stores
  (`Lighting.Lights`) and the only part of it the relight reads (its light rows
  in `SdfMeshIrradiance.Gpu.cs` and the CPU reference's `Shade`). A value only
  the views read never recaptures: a directional's penumbra slope (`Param`),
  which `WorldEnvironmentResolve.Sources.cs` derives every tick from a sourced
  star's distance to the viewer, moves the views' shadows and nothing here.
  Traced point, spot, line and face lights are read whole and keyed whole. The
  projection is the one door: the capture stores nothing else, so a field the
  relight comes to read must be added to `RelitDirectional`, or the relight reads
  its zero.
- **Each read value is measured on the authored grid**
  (`render.indirect.lightingGrid`, `SdfIndirectLightingGrid`): a direction on
  `directionDegrees`, a colour, a weight and a sky texel on `radiance`, an
  opening's picture mean on `openings`. The grid
  is stateless, a function of the current frame and never of the last capture,
  so a drain stays a function of the scene, the windows and the captured values.
  Steady motion then recaptures when it crosses a grid line, a few times a
  minute for the standard's day and its companion star, not every tick. This is
  the same shape as the light-change windows in the resolve (a still pixel
  restarts only when its phase moved past `SdfResolvePhaseChange`): a change is
  counted by a measured bound, never by identity alone.
- **The sky counts by the texels the relight reads** (`Lighting.SkyMatches`,
  per probe `ChangeOf`'s sky groups). A layer only the camera sees
  (`visibility: camera`; the standard's cumulus and stars) is not in the lighting
  map (`SdfSkyEnvironment.IsLit`), so its drift recaptures nothing and the
  probes do not follow it.
- **A counted change is a change in full.** It moves the version, it is a jump
  or a new epoch where `Jumps` and the lights' key say so, and each
  probe is due, or waits for its age deadline, by `ChangeOf`'s per-probe bounds.

`MeasurementPending`, which the settled stamp and the edit loop's `lit` read,
holds while any counted change is owed and at no other time. A change counts
from the frame that finds it, not from its capture: a frame that does not
converge its lighting captures at most once a `LightingInterval`, and a
change found inside that interval holds the `capture-waiting` term until its
capture owes the probes their relight, so the stamp never reads settled with a
change it has not counted. A new geometry is captured at once, interval or not,
since a capture holds the installed scene's materials and emitters
(`MaterialsKey`): a relight under a capture taken before its scene shades
every hit with the wrong materials, and the next capture throws that light
away. A held scene with
ticks running therefore settles once its drain lands, and only the next grid
crossing opens it again. Every figure it prints is a moment's state, never a
running total: the worker's term carries what its list still owes
(`worker-owed=<traces>t/<relights>r`, bounded by the windows' probes) and,
while it waits for the device, the take's refusal and the queries pending and
in flight. Under a moving lighting it adds `moving-geometry-settling:` and the
geometry terms that hold (`GeometryTerms`: a scene build, `trace-owed`, a
refill, unwritten or unpublished traces), under which no relight rate can
converge, and otherwise `moving-no-relight-cycle` or `moving-relight-behind`.
A stamp that keeps naming `trace-owed` under a still camera names a scene that
keeps changing: read the `[sdf.mesh-gi] scene` lines' `floors` and `changed`.

A lighting that keeps counting changes faster than the volume settles is a
moving lighting (`MovingLighting`): eight captures in a row with no frame
finding the volume at rest between them. It does not matter whether it moves
every frame (an unsnapped day clock) or a grid step at a time (a star crossing
the grid every few seconds while a drain takes longer). Under it the volume is
converged once its geometry has settled and its relight cycle keeps every
level within its age bound (`Converged`), the bound the light trails the
lighting by. A frame that finds the lighting unchanged ends the run only once
nothing is left to settle, so a single change, or one the volume drains before
the next, is waited out in full. `world.wait bakes` reads the lighting only
through the engine's readiness, which holds for it only while a frame converges
its lighting (`SdfWorldResidency.LightingPending`): under `world.lockstep on`
it waits for the drain, and free-running it does not, so a free-running reading
of the light reads the settled stamp or `world.wait iteration`.

How wide a moving lighting's disturbance is, and why: a directional light that
turns changes the direct light at every hit that faces it and moves every
shadow edge it casts, so every probe whose hits it reaches owes a relight
within its age bound, and so does every probe that reads their bounce. That is
the whole window wherever the light falls, so the relight demand is each
level's read probes over its age bound, summed (the `needed-per-second` the
`[sdf.mesh-gi] behind` line prints), and a device whose relight rate falls
below it is truthfully `moving-relight-behind`. Holding a reading still means
holding every clock that turns a light: a gallery root imports the day and the
companion star, so hold both `day` and `pair`
(`world.row.set state <row> advance {"perSecondNumerator":0,"perSecondDenominator":1}`
for each); holding `day` alone leaves the companion crossing the grid every few
seconds. A moving body is no part of this: a row whose root moves
(`WorldPlacement.MovesRoot`: it rides a body, turns or shifts) draws as a
dynamic draw, which receives the volume's light and casts none into it
(`SdfMeshDraw.InStaticScene`), so a turntable owes no probe anything, and a
light anchored to such a row is never traced (`WorldEnvironmentResolve`'s
`ApplyAnchors`). A static change owes only the probes its box reaches: a hit
set it meets is traced again, and a probe whose hits it missed keeps them
(`SelectBatch`'s unchanged reach) and relights keeping its local cube where no
change meets a point light's segment (`ReusesLocal`) and each directional's hit
visibility where no change meets that light's shadow rays (`KeptLights`).

A device relight keeps each directional light's visibility from every fixed
hit (`SdfMeshProbeRelight.KeptWord`: a bit a hit, and the direction it was
traced along) and the next relight of the probe reads it instead of tracing
that light's shadow rays again, where the light has not turned, the probe kept
its hits and materials, and no change meets its rays. So a relight traces
shadow rays only toward the directionals that moved: a held sun under a moving
companion star costs the companion's rays alone, and a drain's bounce passes,
under one lighting, trace no directional shadow ray after the first. The device
compares the cached direction with the light's bit for bit, since the cache
holds what the device last committed, which a batch the host dropped may have
written. `sdf.mesh-gi.visibility-kept` counts the lights kept.

The evidence that set this rule: on the tree lab with the day held, the volume
captured the lighting at its interval cap (about ten times a second) and, under
lockstep, once and with a whole drain on every tick. Holding the cumulus drift
changed nothing, holding the `pair` clock (the companion star's orbit) stopped
it, and giving the companion an authored angular radius (so no penumbra slope
is derived from its distance) while the clock ran left three captures in 300
ticks, its grid crossings. With the key on the relight's inputs, the same lab
moved its lighting version about once every three seconds as the companion
crossed grid lines, while a drain after each took longer, so until a moving
run counted those steps the edit loop's `lit` stayed pending for minutes. The
commits that added this section carry the runs.

## Debug-world corner and boundary checks

These read the debug world's test room and hall, which no agent boots while
the gallery is the focus (AGENTS.md); they wait until the owner restores
debug-world validation, and a lane asks for them only as a verification
request. Use a fixed camera for comparisons so chase collision cannot change
the view.
Each row gives `body.pose` arguments, then `view.override camera look` arguments
(eye and target). Capture settled `indirect` and `off` views at each location.

| Location | Body pose | Camera look |
|---|---|---|
| Outer hall wall | `7.01 0.02 -5.35 307 0 0` | `4.6517 1.759 -3.5533 7.01 1.3 -5.35` |
| Along the hall | `17.33 0.07 24.30 271 0 0` | `14.3657 1.759 24.3516 17.33 1.3 24.30` |
| Teal room corner | `4.60 0.07 29.76 152 0 0` | `5.929 2.188 27.222 4.60 1.3 29.76` |
| Outdoor control | `-8 0.07 -10 225 0 0` | `-11 3 -13 -3 1 -5` |

For exposure, turn `gallery.lights.all on` and inspect the lift after
`gallery.lift 0` and `body.pose 16 0.1 38 0 0 0`. A fixed interior eye clear of
the avatar is `view.override camera pose 16 2.3 37 180 10`; the hanging
basic shapes sign is visible from `view.override camera pose 18 2.8 16 270 0`.
Read the primary view's meter after the scene and lighting settle, and during
changes: an initial `meter=none` alone cannot establish that a settled room has
no visible probe. Keep the authored exposure bounds and world headroom intact.

A cold Vulkan boot shows a near-black shaft with no meter until the static draws
are ready and the three-sweep GI completes; capture only after that, and
compare Vulkan with Direct3D on the same source state with all geometry settled
([open items](../../../../docs/plans/open-items.md#vulkan-regressions-and-gpu-robustness)
records the remaining shaft difference).

The runtime trace and relight run on the GPU. To
time them, pose the teal corner (`world.lockstep on`, `body.pose 4.60 0.07 29.76
152 0 0`, `view.override camera look 5.929 2.188 27.222 4.60 4.2 29.76`), warm
once, then switch `world.indirect high`, `world.wait 5`, `world.indirect
medium`, `world.wait 5` and read the two `[sdf.mesh-gi] done … seconds=` lines.
Read `gpu-rays`, `gpu-trace-nanoseconds`, `gpu-relight-nanoseconds`, selection
and meter counters beside the main residency's done lines. Trace timestamps
include upload and readback; the ray count includes placement trial rounds.
Compare deltas over a matching workload, not startup totals from different
camera histories. Timing is the lead's quiet-window reading; one beside other
CPU work is not a backend speed comparison. GPU execution time alone does not establish
the full trace/relight wall cost or the lockstep frame target.

Read `world.exposure` in the hall. Double the outer-wall camera's distance,
and move the hall camera and target 8 m along +X, to check that moving the
toroidal volume creates no rectangular wall patch or bright distance band.
The teal corner must also stay closed high up where its walls meet the roof;
checking only the lower stepped strip misses the diagonal-probe case.
Aim the same eye at `4.60 4.2 29.76` to inspect that junction: a triangular
bright patch there, in both indirect and final shading, is the probe above the
roof admitted through the rays that graze past the roof's edge, which depth visibility must close. Do not infer a clean roof from the lower reference view.

## Lighting-switch convergence checks

These poses stand in the debug world's caldera and auction, which no agent
boots while the gallery is the focus (AGENTS.md); they wait until the owner
restores debug-world validation, and a lane asks for them only as a
verification request.

How fast the main volume catches up with a lighting change is read from probe
ages, not from stills. In the debug world, windowed, once
`world.wait bakes` settles hold the day at noon and the companion star
(`world.row.set state day advance {"perSecondNumerator":0,"perSecondDenominator":1}`,
the same for `pair`, `world.state.cell.set day $value 0.5`) and pose body 0 at
`0 0.02 -10`. Wait
for the main volume's `[sdf.mesh-gi] done` line (its `triangles=` runs to
hundreds of millions) and note its `seconds`. Then:

- **A switch over a settled window.** Set `day` to 0.9, then 0.5, reading
  `world.probe 0 0.05 -12 0 1 0`'s `lighting-version`, `relit` and each
  level's `age-p50` and `age-max` every 60 ticks. The version moves on the
  first read; the ages say when each level caught up.
- **A switch during a refill.** Pose the body at `spawn:auction`, wait 600
  ticks, then in one script pose it at `16 0.05 -24`, set `day` to 0.9 and read
  `world.probe 16 0.1 -26 0 1 0` the same way. This is the case where stale
  relights compete with the new window's traces (`SdfMeshIrradiance.Work`).

Read the main residency's `trace-jobs=[…]` in `world.residency` beside the
ages: origins a trace job (units over jobs) show whether placement trials share
rounds. Ages count wall seconds, so a loaded machine slows them; compare two
builds in back-to-back runs with the same script.

## Gallery isolation checks

These run on `worlds/gallery/gallery.puck`, which stands the gallery at the
same `galleryFrame` as the debug world, so the poses below hold there; a lane
asks for them as a verification request. Light every level
(`gallery.lights <level> on` for levels 0 to 3; `gallery.lights.all` is a
debug-world control) and leave the blinds down. Additional fixed
`view.override camera look` poses are:

| Exhibit | Body pose | Camera look |
|---|---|---|
| SPHERE, level 0 | `18 0.07 15 0 0 0` | `23 2.4 14 23 1.1 16` |
| Spun outlines, level 0 | `18 0.07 31 0 0 0` | `30.8 2.4 30 30.8 1.1 34` |
| SPIN roof junction, level 3 | `18 13.57 18 0 0 0` | `23 15.5 16.5 23 17.7 21` |
| COAT, level 2 | `18 9.07 22 0 0 0` | `25.6 11.2 23 25.6 10.3 25` |

The SPHERE (`finding-sphere-step`) must shade continuously across its front,
without a split or patch from the plinth or hanging sign. The floor is shadowed in
`shadow`; do not attribute an indirect-view line to sun cascades. Angular surfaces remain sampled support; a receiver all depth tests reject has
no measured light.
The SPIN dotted ceiling seam reproduces in
beauty but not in `indirect`, `normals` or `shadow`
([open items](../../../../docs/plans/open-items.md#lighting-and-gi)
records the experiments).

COAT's authored `specular: 0.35` is dielectric F0, not coat strength: it
reflects a substantial neutral environment over its red diffuse albedo.
`coat` currently adds a direct-light lobe in `sdfMaterialSpecular`; it is not
read by the environment-reflection branch in `sdf-light-stage.hlsli`. Compare
the material with coat disabled separately from changing its base F0 before
attributing a pale colour to the coat layer: coat zero leaves the salmon colour,
while coat 0.5 with base F0 reduced from 0.35 to 0.04 restores a saturated red.

See the [handbook](../../../../docs/rendering/sdf/handbook/lighting-and-shading.md#the-mesh-paths-irradiance-volume)
for the lighting model and [verification](../../verification/SKILL.md) for GPU
leases and named, device-free World runs.
