# Residency follows what is observed

As a world grows, what the player can see should be built, loaded and kept
first, and what nobody sees should cost little. This decision settles which
layers may follow the observer, how passive engine help and an author's explicit
choice combine, and where portals fit.

The owner set the position: passive help from the engine everywhere and an
explicit choice by authors (Metroid Prime style areas joined by doors) are
complementary, and asked whether portals are the right abstraction for the
explicit route.

## Only presentation follows the observer

A layer may depend on what a player observes only if two machines with the same
document and the same input could differ in it without differing in state. That
admits presentation and caches whose results do not depend on when they were
filled:

- **May follow the observer:** GPU residency, bake order, store loads and
  landing, the choice of level of detail, the GI window, light selection, and
  nested-view and screen rates. So may what a remote peer is sent, which is
  disclosure, not authority.
- **Never follows the observer:** simulation, rules, physics, sleep and wake,
  machines and world rates, door and portal state, admission, reservation and
  transfer, which sessions open, and the compiled document.

The project graph already holds the line: `Puck.World.Server` does not
reference `Puck.SdfVm`, and contact reads the field program or the distance
grid, never a baked mesh. Sleep stays contact-driven, and pause is never
view-driven ([worlds](../architecture/worlds.md)). With several players, one
authority steps everything; each client keeps residency for its own views, and
split-screen seats and nested views are separate demand points whose demands are
united, so no player's position constrains another's.

**Presentation rates stay tiers.** The 30 and 15 Hz presentation tiers are
kept rather than a continuous rate. On a fixed grid a floor's period is whole
refreshes (`PresentationRate.GridSteps`), and with a 30 Hz tick on a 60 Hz
display only every other refresh is free of a step, so the useful periods are
two and four refreshes, which the tiers already are; a continuous rate would be
quantized back to them and add no placement freedom.

## Portals are edges; worlds and areas are nodes

A Metroid area is a node: geometry made resident as a unit. A door is an edge
whose far side must be resident before it is seen or crossed. All three drafts
reached the same answer: portals and areas are complementary, and neither
generalizes the other.

Puck's portal is already a general edge. It is a face with a frame isometry, a
window through an off-axis frustum fitted to its glass, and an authored
fallback. A pair in one world carries a body through in place
(`destination: "self"`, the debug world's link, fall and mouse-hole pairs;
[a portal is a plane](engine-design.md#a-portal-is-a-plane-a-body-passes-through)),
and a door onto another world adds the crossing transaction.

Across worlds the node is the delivered scene. Seats, windows and full-scene
skies that may read the same authority scene join its residency on the device.
Each output keeps its own view and delivery proof. The scene publishes mapped
display demand, and preparation can advance a bake and its uploads before a
view needs to render. The view graph can also reserve a minimum-size arrival
image for a reachable window. The
[streaming and memory plan](../plans/streaming-and-memory.md) covers the move
from whole-world residency to authored areas.

Making every room a world would turn each doorway into a reserve-and-commit
transfer, stop physics and rules at every door, and give every room its own
tables, a probe table of about 193 MiB among them. Making a portal a kind of
area would lose its isometry and its crossing.

The primitives:

1. **World** (exists): the authority and its document, with one residency per
   endpoint whose lifetime follows its sessions.
2. **Portal face** (exists): the frame map, the crossing and the window. It
   also hands the selector a *mapped demand point*: the viewer's eye taken
   through the face's isometry into its destination, in the same world or a
   routed one.
3. **Residency selector** (policy, one per presentation across its residencies):
   turns demand points into priority per group and level for bake, store loads,
   landing, GI placement, and eviction. It feeds the engine job scheduler; its
   machine-byte budget is a reservation from the job system's single physical
   byte-accounting owner. Demand snapshots are published safely for parallel
   view recording; workers never read a selector while it mutates.
4. **Area** (new, optional, authored): a named volume with openings, its members
   found by containment, an opening being an aperture or a portal face. It
   reuses an existing volume vocabulary rather than adding a kind of volume.

A door is not an engine primitive: it is a creation in the standard package
whose opening a state binding closes.

## One selector, passive by default, explicit by choice

The selector supplies residency policy to the
[engine job system](../plans/engine-job-system.md), which owns
scheduling and physical byte accounting. Rings, areas, and portals contribute
demand and priority rather than creating executors.

- **Demand points** are every view's camera, every seat, every mapped eye
  through a portal face, each led along its velocity by the landing latency
  (the valley plan's "planned against the authored flight speed").
- **The passive default needs no authoring.** A group's priority comes from its
  projected size and error at the nearest demand point: the tier demanded is
  the coarsest whose cell stays under half a display pixel there
  (`SdfMeshTier.Of`), and a finer tier replaces the resident one only once the
  demand has held for `SdfMeshTier.HoldFrames`, so nothing thrashes at a rung
  ([virtual geometry](../plans/virtual-geometry.md)). It is the
  reasoning a mesh's collapse levels already switch by at draw time
  ([a raster pass draws only what it can show](rendering.md#a-raster-pass-draws-only-what-it-can-show)),
  applied to what is baked and kept.
  Rings at fixed metre radii are rejected in favour of the projected-size
  rule, because it follows the existing ruling, holds at any scale from a card
  to a mountain, and needs no tuning. The coarsest level
  stays resident within the far distance while the budget allows. A group that
  has not landed has no recorded error yet, so its planned box stands in: a box
  whose diagonal projects past a pixel is demanded, and the work that lands it
  (its lattices, its CPU stages, its store load, its words in the mesh region)
  goes nearest first, by the pixels a metre covers at the box
  (`SdfMeshDemand`). Ordering by projected size alone ranked far terrain and
  shells above the occupied room's small parts, which then landed no sooner
  than in document order.
- **An area only adds demand.** While a demand point stands in an area, the area
  and its neighbours through open or soon-to-open openings are demanded whole.
  It raises priority and never lowers it, so an author uses it where the passive
  rule mispredicts: a long sightline through a door, a wing that should arrive
  as a unit, or a world over budget, where whole unoccupied areas go first.
- **Portal destinations** are demanded from the mapped eye, so a painting's
  quarter-scale room is ready at its frame though it lies far away in world
  coordinates. A routed residency keeps its session-driven lifetime; demand
  orders its work and decides how much it holds for presentation, and replaces
  rendering a hidden view to make it bake.
- **One reservation** across every live residency, granted from the job
  system's physical byte-accounting owner and applied by selector policy. A
  byte is admitted before it is allocated, in the pool of the physical memory
  it occupies. Eviction goes by priority, never wholesale and never refused on
  a miss ([machine budgets are bytes](rendering.md)), and a device that
  refuses a growth lowers the budget instead of ending the World. A mesh
  region's limit is what its grant reserved for it
  (`SdfResidencyGrant.ReserveGrowth`), never past the region's `GpuRegion.MostBytes`,
  and the residency's detail budget never passes the limit's share
  (`SdfResidencyGrant.Budget`): a list the region would refuse presses the
  budget, so the bake coarsens detail before it leaves a hole, on every
  backend and whether the region is mapped or grows by copy. Storage the
  draws can do without (a product waiting beside the mesh it replaces, a
  mesh no list names) is held to the residency's share of the elastic budget
  (`SdfResidencyGrant.HeldLimitBytes`), never to the room the pool shows:
  that room belongs to the fixed storage of views that have not opened yet,
  and a region that filled it would push that storage past the pool's limit.
  A share that falls under what the region holds takes that storage back
  (`SdfMeshRegionArena.SetLimit`). A drawn mesh and a kept floor stay, since
  refusing either leaves a hole, and the budget coarsens the drawn meshes.
- **A refusal never ends the World.** The account refuses only storage whose
  holder can do without it: an elastic, workspace or cached owner past its
  floor, an allocation made as a replacement, or work that can wait. Storage
  that cannot give way is admitted past its pool's limit and past a device
  profile's authored bars, counted against its taker, and marks pressure
  (`MemoryAccount`). A bar is a play budget the process degrades under. A
  device profile's bar on device memory leaves headroom under it
  (`MemoryAccount.SetDeviceBar`), as the host's does, so storage admitted
  past the limit still lands under the bar while the elastic owners give
  its room back.
- **Authoring's waits never trim play.** A bake job with no slot of the
  authoring pool free waits for one (`MemoryAdmissionReading.AuthoringWaits`,
  never a refusal); it marks no pressure, since play's caches during a bake
  hold the bake's own output, which the next read restores. Only
  play refused under its bar, storage past a limit, a pool's growing excess, the
  system's low-memory signal and a device refusal mark pressure, each counted
  (`MemoryAdmissionReading.PressureMarks`). A trim never shortens a published
  mesh's idle window (`SdfMesh.IdleSeconds`): the reads that follow a landing
  would restore planes let go before it.
- **Fixed storage steps down before it reads over the limit.** Fixed storage
  that can be made coarser states its sizes as a ladder, finest first and its
  floor last, and reserves through one door
  (`MemoryAccount.DeviceReservation.ReserveRung`): the finest rung the pool's
  room holds is reserved, and only the floor is ever admitted past the limit.
  A rung counts its change from the peak held, so a pool that a limit, a bar
  or another owner's floor pushes over steps the holder down until the pool
  is back under it; a finer rung is taken back only when the room holds its
  rise twice, so a holder never steps up into its next step down. A ladder's
  peaks fall from its finest rung to its floor, and the rung held is found by
  the key its holder names it with (the irradiance volume names a layout by its
  table), so a ladder that gains or loses rungs still knows which are finer.
  The room a rung is weighed against counts only the bytes an earlier step down
  gave back that the resources still hold, never what they hold past their
  reservation for another reason. A plain reservation of the same holder
  leaves its ladder. The order
  follows the classes: elastic detail, workspace and caches are refused
  first, then each laddered fixed owner steps down a rung at a time as it
  next reserves, and the floors alone pass the limit. The irradiance volume is
  the first such owner (`SdfMeshIrradiance.Reserve`): the views' tier and
  levels, then the coarse volume, then one level fewer at a time down to its
  coarsest level, its floor. A floor's own convergence work is part of the
  floor, so once a laddered reservation stands on its floor rung
  (`MemoryAccount.DeviceReservation.AtFloor`, `SdfLightingHold.AtFloor`), its
  background GPU work (`ISdfGpuWorkClient.IsFloorWork`, `SdfMeshProbeGpuWork`)
  reserves its slot workspace through the same floor door
  (`SdfGpuWorkHold.TryRaise` with `forced: true`, shedding free slots first
  when room is short) and is admitted past the limit without refusing or
  cancelling its batches, while optional acceleration-structure builds still
  give way. A render graph's replacement and a shadow anchor
  past the first are refused while their standing storage keeps drawing, so
  only the installed graph and the first anchor are floors. Each change of
  rung prints a `[memory.step]` line naming the owner, the rung and the room,
  and `host.memory` counts `step-downs` by pool and by reservation with the
  reservations standing below their finest rung (`stepped`).
- **A bake's answers hold their room before its groups do.** A mesh bake's
  readback (`SdfMeshPathBake.ReadbackOwner`) reserves its whole window
  (`SdfMeshPathBake.ReadbackBytes`) as a slot of the authoring pool at the take
  that first promises an answer. It keeps the window
  while any of the bake's groups holds an admission or any answer is in flight,
  and lets it go exactly when neither remains. The bake's group tally keeps the
  window beside the admissions under one lock and settles it at every change
  of either. A group counts from its admission until it is done, retired or
  parked, whether or not it is listed, so a restart that unlists
  every group never reads as none. A parked copy's answers are behind it, so
  its group gives its slot back and the window gives way to the copy's
  room. A take asks for the window before it admits any group, so a group's
  admission never takes the room its answers need, and a take the pool
  refuses admits nothing and waits for the room epoch to move. A readback
  asked for only as its answers grew either deadlocked against the admitted
  groups, which held the room, or had to be granted past the room.
- **Nothing admitted is refused.** Authoring work (a bake) is admitted once,
  for a peak that covers every allocation it makes, into a slot of the
  authoring pool, and from then on the account grants every charge it makes:
  a charge past its slot is an estimate error, counted
  (`MemoryAdmissionReading.Overrun`) and never refused
  (`MemoryAccount.Owner.TryAcquire`). The pool is carved when no slot is
  held: the machine's free memory, after the process gave back its own
  garbage, less the authoring margin and what the host pool holds and has
  promised (`MemoryAccount.CarveIfIdle`). It is carved, holding that budget
  and no more, into whole slots of five size classes, 4 MiB to 1 GiB, each
  four times the last, and one 1 GiB progress slot only finishing work takes
  (`TryReserve` with `finishing: true`). While slots are held the pool follows
  the machine without taking a slot back: a refused job that finds the free
  memory come back grows it, and memory that falls retires slots only as they
  come back free. A job takes the smallest free slot that holds its peak or
  waits; it moves down to a smaller free slot as its peak narrows, and up only
  by taking a free slot. A bake is two jobs: a group's sampling job holds a
  slot for its final lattice, which it allocates before its first slab is
  submitted, and its finishing job (the refinement, sized by its plan, through
  the contour and the landing) takes a slot at the refinement queue's door,
  giving the sampling slot back in the same step. The progress slot makes the
  queue always move: while a finishing job holds a slot it will end, and while
  none does, the progress slot is free for the head. A finishing job past
  1 GiB grows the progress slot by free slots and waits for the rest, which
  the jobs still running give back; a job larger than the whole pool runs once
  every other holder waits on it, past the pool and counted
  (`MemoryAdmissionReading.PastPool`). The account's forced allowance and its passed total, the bake's
  forced first admissions and its readmission of a group whose stage was
  refused were each the answer to a refusal of admitted work; with no such
  refusal, none remains. In a player's build (authoring on the play bar,
  `MemoryAccount.SetAuthoringOnPlayBar`) authoring reserves within play's
  room as play does, and a charge past it marks pressure and is still
  granted.
- **The pool's budget starts from what the machine has free.** The carving
  reads the OS's admissible memory (free physical memory, no more than what is
  left of the commit limit), so the memory the process cannot refuse (a
  driver's mapped shader cache, mapped files, images, code, the runtime's and
  collector's heaps, the allocator's slack, and files on a memory-backed file
  system such as Linux's tmpfs) is already out of it by construction; the
  account credits back only its own owners' bytes. The process's own garbage
  is given back first (`MemoryAccount.ReclaimForAuthoring`: the native
  allocator's freed pages every carving, a managed collection when enough was
  allocated since the last), since a carving that counted it as used would
  keep the bake small for its whole run. `HostMemory.WalkProcess` names those
  bytes in `host.memory`; it explains the budget and does not compute it. The
  carving prints one `[memory.pool]` line, and Linux's memory pressure signal
  is not read, since nothing waits on it.
- **The shares follow the work.** The carving's even split across the size
  classes (`MemoryAccount.SlotBytesOf`) is only the starting shape: a job whose
  class has no free slot splits the smallest larger free slot into four of each
  class below it, or merges free slots of smaller classes whose bytes make one
  of its class (`MemoryAccount.TakeClassLocked`). The sizes divide each other,
  so a split or a merge moves free bytes between classes and never adds any,
  and no class starves while the pool's free bytes would hold its job. A slot
  is a reservation, not a region: allocation still goes through the process's
  allocator, which gives each worker its own heap.
- **Every admission reads one answer.** The CLI's start admission and a
  process's own pool leave the machine the same margin
  (`MemoryAccount.AuthoringMarginOf`, an eighth of installed memory, at least
  the headroom, which `HostLoadThresholds`' pressure floor reads). `HostProbe`
  reads what each start and hold holds by `HostMemory.HeldBytes`, the figure
  the account samples. A hold teaches `HostStartTracker` its peak as a start
  does (`WorldAdmission.HoldHeavy`'s hold calls `HostStartTracker.Finish`), and
  an offline bake's profile keeps its document (`HostStartProfile.Class`), so a
  whole-world run and a selection of prototypes learn separate windows.
- **What the account names is checked against what the allocators hold.**
  At the samples that read the allocator's committed peak and the private
  resident peak, the account keeps who held what (`MemoryPeakSplit`, printed
  as `private-resident-peak-split` and `allocator-peak-split`): authoring's
  owners and their unallocated slot bytes, play's owners, the host-placed
  device blocks, the bytes no owner names, and the allocator's and collector's
  commit. A bake worker returns its thread's freed pages as each stage ends
  (`MemoryAccount.ReturnThreadMemory`), not only when it goes idle, which a
  saturated pool never does.
- **Memory decides when a bake job runs, never what it computes.** With less
  memory than the scene wants, the bake runs fewer jobs at once, down to the
  progress slot's one finishing job, never different jobs: no tier is stepped
  down for memory, because a tier chosen by memory would make a mesh's bytes
  depend on the machine and on admission order. A mesh's bytes depend only on
  its group's plan, lattice and samples, none of which reads the pool.
- **The bar is read against what it bounds.** The host bar holds what play
  holds and play's part of the private bytes beyond it
  (`MemoryAdmissionReading.BarHeld`, with its sampled peak `BarPeak`); a
  process's peak working set counts shared images, mapped files and, in a
  developer's process, the bake's authoring storage, none of which the bar
  bounds, so it is never compared with the bar.
- **The unit that leaves is a bake tier.** Each group's floor tier, its own
  unrefined lattice (`SdfMeshTier.Floor`), stays as its floor, and the tier a
  view demands is detail above it, so evicting hands the draws back to the
  floor and bakes nothing.
- **The ladder does not end at the floor.** Past its floor a tier coarsens the
  lattice itself, down to a rung whose cell fits only a few times along the
  group (`SdfMeshTier.Coarsest`), so a group a view resolves at a few pixels
  holds a few cells. A ladder that ends at the floor prices every far group,
  and every world behind a small glass, at its floor: the debug world's
  floors alone are most of its mesh region and most of its groups draw
  theirs.
- **A tier that changes nothing is not a rung.** A tier reaches a mesh only
  through its final lattice, which spans the box the coarse search settled, so
  once that box is known the lattices of every tier at or under the floor are
  compared, and a run of tiers that refine alike is one mesh. A demand asks the
  coarsest tier of such a run (`SdfMeshPathBake.CanonicalTier`), a bake already
  started at a finer one loads the equal stored rung instead of sampling, and a
  ladder fills only the rungs that differ. Each tier is its own store key, so
  without this a large part whose refinement stops at its most factor bakes the
  same mesh again under every finer tier's key, paying the refinement's seconds
  and memory peak each time.
- **The bias stops at the floor.** A budget's pressure coarsens a demand as
  far as the group's floor and no further (`SdfMeshTier.Demanded`); only what
  a view cannot resolve finer holds a coarser lattice. A bias that reached
  past the floor took the world a player stands in down to a few cells a
  group, lettering and thin parts first, to pay for storage detail does not
  own. Memory the floors cannot give back is the fixed classes' to give.
- **Prediction decides arrival, and observation decides retention.** What a
  view would resolve is computed ahead from planned boxes, so a turn or a
  first sight finds its meshes. What a pass actually used is read back, and
  under pressure detail nothing uses leaves before detail in view coarsens.
- **Residency is broader than visibility.** Shadow casters and GI blockers
  within their support regions stay resident though offscreen, and the
  full-detail floor reaches at least as far as any interaction, since picking
  reads the GPU.

## One account counts physical bytes, by pool

"One byte authority" means one account (`MemoryAccount`) whose owners charge a
pool of physical memory. Separate budgets per holder would need a new share
for every holder and count unified memory twice; a device budget authority
beside the account would make two authorities that promise the same bytes on
unified memory.

- **Three words are kept apart.** A *pool* is one physical memory
  (`PhysicalMemory`): host and device on a discrete card, host alone on unified
  memory (`GpuMemoryProfile.UnifiedMemory`). A *segment* is what an API budgets,
  a DXGI segment group or a Vulkan heap; every segment lies in one pool, and
  several may lie in the same one (RADV on an APU reports two heaps that split
  one memory). A *role* (`GpuMemoryRole`) is what the caller asked for: it
  attributes and does not place.
- **An allocation is charged once,** to the pool of the segment it was placed
  in, and admitted only when that pool's spend limit and that segment's own
  limit both hold. The segment is a second condition on the same charge, never
  a second charge. The pool follows placement (the memory type's heap on
  Vulkan, the heap's segment group on Direct3D 12), and the ledger keeps role
  and placement both, so an allocation whose role and placement disagree is
  counted rather than debited to the wrong memory. The managed heap and native
  allocations always charge host memory.
- **The limits come from the APIs' readings.** Direct3D 12 reads each segment
  group's budget, usage, room for reservation and current reservation
  (`DirectXVideoMemory`); on a unified adapter only the local group is read.
  Vulkan reads each heap through `VK_EXT_memory_budget`, never summing heaps,
  and without it the heap sizes stand in and the reading says it is an
  estimate (`GpuMemoryReading.Estimated`). A segment's spend limit is its
  budget less the larger of a tenth of it and the account's headroom, the
  headroom taking at most a quarter of the budget so a small segment (a
  host-visible aperture) keeps room (`MemoryAccount.SpendLimitOf`). A device
  pool's limit is what its segments hold plus the roomiest segment's room
  (`MemoryAccount.LimitOf`), so a small segment's room is never promised to
  storage only the main segment places. On unified memory the one pool takes
  the host's limit and a device allocation obeys its segment's limit as well.
- **A reading refreshes on a signal or at a low rate, never inside an
  admission** (`GpuMemoryReadingRefresh`): when the API signals a change
  (Direct3D 12's budget-change event) or the device changes, and otherwise at
  most once a second, since usage moves with every allocation and no API
  signals it. A reading's serial moves only when a budget, the segments or the
  estimate change, because what derives from it (the spend limits) derives
  from budgets. No thread polls.
- **The OS reservation is a hint.** The bytes the process cannot run without
  are passed to `SetVideoMemoryReservation`, clamped to what the reading says
  may be reserved (`DirectXVideoMemory.Reserve`). The OS weighs it; the
  account never counts on it. On Linux no memory manager absorbs an
  overcommit, so the limit is a hard ceiling there and reserving before
  allocating is mandatory.
- **A device byte is admitted before it is allocated.** The caller reserves its
  peak (a growth reserves the old and the new buffer together); the backend
  asks the admission door for a grant against that owner
  (`GpuDeviceMemoryWork.TryAdmit`, the only maker of a `GpuMemoryGrant`); the
  native allocation runs, and if the device refuses, the grant is returned and
  the caller keeps what it had; `GpuDeviceMemoryWork.CountAllocated` takes the
  grant and charges the block to the owner, consuming its promise; a released
  resource stays charged as retirement until its fence passes. Two callers can
  no longer spend the same spare bytes, because the promise is taken under
  the account's lock before either allocates.

What enforces each invariant of the account and the background work beside
it:

- *What a pool holds and has promised stays under its limit through every
  admission,* apart from storage that cannot give way and authoring's charges
  past its slots, both counted: one private arithmetic in the account, which
  its three doors call. A limit that falls leaves what is held standing, read
  as `MemoryAdmissionReading.OverLimit`.
- *A grant is settled once:* `GpuMemoryGrant` refuses a second settlement, and
  its credit and the promise it comes out of change together under the
  account's lock.
- *A pipeline's promise ends with its build:* the reservation is one sum of
  what the instance owns and promises, and the build's promise is cleared
  where the build is taken, on each of its three ways out.
- *A slot is taken from the carving it was counted in:* the authoring pool is
  carved only while no slot is held, and every slot is given back once
  (`MemoryAccount.Owner.ReleaseReservation`).
- *A region's buffers are allocated only under its reservation:* the tables
  reserve before they plan (`SdfResidencyGrant.ReserveGrowth`) and the arena
  places nothing past what was reserved (`SdfMeshRegionArena.SetLimit`). The
  guarantee stops at the owner: every residency's region shares one account
  entry.
- *The residencies' budgets are one sum:* the selector computes every budget
  from one reading under one lock, and they add up to the elastic budget.
- *A job's completion wakes the host's wait:* one door submits a job
  (`SdfGpuWork`'s own submit) and asks the slot's fence for the wake as it
  does. A service runs only between a frame's present and the next control
  phase, through the pacer's forms of the door (`HostWaits.Pace`, and
  `HostWaits.PaceOn` for Direct3D 12's swap chain wait).
- *What a job reads is neither rewritten nor released before its fence:* the
  lease is stamped in the one door that submits a job, and the tables'
  retirement door and upload read it.
- *What a job holds is reserved before it is allocated:* the slot door is the
  only place a slot's buffer is created. It stops at the owner: idle buffers
  of another service stand against a floor until they go, within
  `SdfGpuWork.IdleSeconds`.
- *The bake's backlog is wall time on both sides:* `SdfMeshBakeBacklog.Holds`
  is the one test, fed by each worker's timing of the stage it ran.
- *The GPU credit lies between a bank's worth and the debt's floor:* one
  private write lowers it (`SdfGpuWorkBudget`), and a settled charge passes
  `SdfGpuWorkBudget.MeasuredWithin` first.

## A world is resident once, and an instance is an overlay on it

The owner's bar is that "a world is resident once however many views show it"
(AGENTS.md). The lead's design ruling from it: what is a function of a world's
content (its document and static field) is held once a presentation, and only
what an instance's own state changes (its bodies, its state-driven lighting,
its transforms) is held per instance, as an overlay. Where two instances
differ in lighting inputs, the lighting and shadows that depend on them stay
per instance until the inputs match.

Two shapes were weighed. One residency a content, with each instance an
overlay of tables over shared ones, holds every content-derived store once by
construction but rebuilds the tables, the bake and the lighting around two
frames. Residencies that stay a frame each, with every content-derived store
keyed by content at its own door, share only what is keyed alike. The second
is built first as the content half of the first, since the stores it keys are
the stores the overlay shares.

- **A store's entry is keyed by content identity, and a residency of the same
  content resolves to the existing entry.** Each store's one door enforces it:
  the region places a mesh once whichever residencies name it
  (`SdfMeshRegionStore.Plan`); the library hands one mesh to every group of one
  geometry and tier; the trace scene takes the geometry another scene built of
  the same positions and level (`SdfMeshIrradianceScene.GeometryKey.Of`), and
  every bottom is claimed by geometry. Scenes in the same coordinates share
  observer demand (`SdfFrameContent.BorrowedDemand`). The guarantee stops at a
  shape only one program draws, at the lighting and at the shadows: a world's
  shadows bind its dynamic casters, which are instance state.
- **An infinity layer is held once a content.** An entry is keyed by what it
  shows (`WorldScreenBinder.InfinityContent`: the source mirror, the hosted
  session's token, the spec, a far layer's prototypes and, for a world that
  holds screens, the depth they open at), enforced at the two doors an entry
  enters and leaves a root by (`JoinInfinity`, `LeaveInfinity`).
- **The trace takes the detail the probes need.** Each static mesh traces its
  coarsest collapse level whose measured error lies within
  `SdfMeshIrradiance.TraceError`, the receiver's normal bias, so a trace scene
  is not sized by view detail.
- **A relayout gives back before it allocates,** and **the lighting reserves
  before it lights** (`SdfLightingHold`), so the elastic budget the bake is held
  to does not fall once the lighting allocates. Each device authors its
  cascades' texels (`WorldQualityPreset.ShadowTexels`).
- **A window of the world the presentation draws comes from the one residency
  that holds it,** even when its session is handed less than the whole scene
  (the card faces of a hiding deal). The lead's ruling kept disclosure whole:
  the authority proves which placements a session's disclosure can vary
  (`WorldSceneShare.SharesContent`), the binder films the session as a view of
  the World's own residency with an audience of its own
  (`SdfViewSnapshot.Audience`), and the session's varying placements are placed
  as copies tagged for that audience alone (`WorldAudienceOverlay`,
  `WorldRigidAssets.ReconcileStatic`). `WorldPlacementAudiences.Varies` checks
  each state input through the same policy path as recipient disclosure
  (`StateCatalog.ReadPolicies`). A response driven by a public row with a
  restricted clock ancestor requires an audience tag too.
- **A scene's read set is the presentation's own reads, so a read cannot be
  missing from it.** The invariant: every state row a scene drawn from a
  document reads is in the rows that decide whether two streams share it
  (`WorldSceneInputs.Rows`, which `WorldRecipientView.SceneIdentity` and the
  share proof read). The door is the presentation manifest
  (`WorldPresentationManifest`): every read the presentation draws binds
  through it, since a mirror slot exists only for a binding it registered, and
  the same walk records each row it binds outside an overlay section (the HUD,
  the interface, the theme and the seats' binding layers, which each view draws
  from its own mirror over the scene, `WorldPresentationLayer`) as a scene row
  (`SceneRows`), beside the reads that bind no slot: a field region's rows,
  which cross as the field view, every row a document value names
  (`WorldStateDocumentValues.ReferencedRows`), and the row of each state clock
  a scene part keys on (`WorldProjection.SceneClocks`). The set is closed over
  the rows a nested row's line reads (`StateCatalog.AdvanceChain`,
  [the disclosure rule](state-and-language.md#a-nested-row-is-read-through-the-rows-it-nests-on)).
  `WorldSceneInputs.Rows` is that set and holds no list of its own. A new
  bindable surface the manifest registers is a scene row unless it sits under
  an overlay section, so the default is the safe one: over-including a row only
  costs a stream its share.
- **No view's draw list holds a draw disclosed to another audience.** Each draw
  carries its tag (`SdfMeshDraw.Audience`, `SdfMeshRecord.AudienceShift`), and
  each raster pass's selection is staged with its view's audience
  (`SdfMeshOcclusion.Stage`, whose audience argument has no default). A tagged
  placement never merges into a bake group, and a tagged draw is never static,
  so the irradiance volume, the distant shadow map and the far product hold
  nothing one viewer is withheld. An audience passes to another session only
  once no copy still carries it (`WorldRigidAssets.CarriesAudience`).
- **A residency's shadow cascades are one set every view reads,** so they
  select the residency's own viewers' casters only while every view of the
  frame is theirs, and the neutral draws alone (`SdfMeshAudience.NeutralOnly`)
  while any view draws for another audience (`SdfWorldShadows.Decide`).
  Per-audience cascades would keep every varying placement's shadow but cost
  a residency's cascades once per audience, against the ruling that a world's
  shadows are drawn once. So while a window of another disclosure shows the
  world, no varying placement casts a shadow in any view.

## A door never waits for loading

Metroid holds a door shut until the next room has loaded. Here that would make
a state change depend on one machine's disk and GPU, so replays and players
would diverge (rule 4). A door opens on simulation terms only: a rule, a key, an
authored opening time. The selector treats the opening as a deadline: demand
reaches the far side through the area graph before the door is reachable. A
miss degrades presentation only: the coarse level, the portal's fallback, or a
crossing's held image, and it is counted. An author who wants the Metroid beat
authors a door that takes time to open. A gameplay loading barrier, if ever
wanted, is a separately designed, ordered and replayed authority event.

What a miss may look like and what normal play may show are different bars.
"Never a hole" bounds the first: a floor, haze, a fallback or a held image
each satisfies it. The [seam ruling](#the-owners-rulings-on-look-and-policy)
sets the second: any of those is a seam when a player sees it, so a crossing
in normal play shows no miss at all.

Two more guards: no rule fact ever exposes whether something is resident, and a
settled capture waits until its views' demanded set has landed, so captures do
not vary with landing time. Bake order affects latency only: a mesh is a function
of its geometry, and its identity hashes only what the bake reads.

## Order of work

[The streaming and memory plan](../plans/streaming-and-memory.md)
holds the build: its order and step names, where each stands against the
code, the decisions it rests on and the reading that judges each step. No
other page numbers the steps. What the build delivers, each taken when the
measured need appears:

- **A measure:** time until everything near the spawn has landed (cold and
  warm), mesh bytes by level, `ProbeCache` bytes after a walk and a valley
  flight, program build and replan time against placement count, and store
  read rate against the landing rate.
- **Near-first ordering:** `SdfMeshDemand` ranks demand by pixels per metre at
  the nearest demand point, and `SdfMeshPathBake.Residency` applies it to
  groups and store loads. This is the base policy for the engine scheduler;
  the occupied room returns first.
- **Lighting on the same demand points:** the lighting reads the selector's
  demand points in place of its own view list (each level of its window
  already centres on every view that fits, anchored on the first:
  `SdfMeshIrradiance.WindowLow`), the irradiance scene and its pending gate are
  scoped to what the window reaches, `ProbeCache` is byte-bounded, and a
  place's lighting is ready before it is first seen.
- **Mapped demand through portal faces**, with a world staged by that demand
  in place of the blanket baking share.
- **Eviction under the byte budget**, by bake tier above a floor. A tier owns
  its vertices, so dropping one frees them.
- **Authored areas**, tried first on the gallery's floors: each level an area,
  the stairwell, the lift shaft and the window bands its openings (the outdoors
  is then an area beside every floor). Distance and projected size misjudge
  floors, since the level above is a few metres away behind a slab; an occupied
  floor and its neighbours through openings rank first, and under a lowered
  budget unoccupied floors evict first. The measure is time until the occupied
  floor has landed, with and without the areas. Approaching an opening raises
  the next floor gradually; nothing switches at a trigger.
- **Source tiles for terrain** as units in the same selector, meeting under
  the [streaming and memory plan](../plans/streaming-and-memory.md)'s
  seam rule, then the moons through routed residency.

Document and program assembly become spatially incremental only if measurement
shows them dominating after this. Area-scoped rule sleep, driven by authoritative
body occupancy rather than views, is legal under rule 4 but is a simulation
design and needs its own decision. Card tables depend on none of this
work; the board game room on level 2 against a spawn in the lobby makes them a
test case for near-first ordering.

## The owner's rulings on look and policy

- A group that has not landed, or was evicted, shows its coarsest level, which
  stays resident within the far distance; where no level is resident it reads
  as distance haze in the world's sky colour, never a hole.
- Level-of-detail switches cut, since the projected-error rule already places
  them below a pixel; a group that lands late fades in with a short dither.
- Closing doors come after the floors: one door in the standard package, its
  opening time authored there, once the scheduler and areas have landed.
- The resident-byte target is set on the RTX 4070; the Steam Deck is a second
  qualification on the same budget mechanism.
- A seam is whatever breaks immersion for the player in normal play conditions.
  A crossing between worlds is seamless when nothing a player sees, hears or
  feels in the controls gives it away: no hitch, pause, correction, camera
  jump, dropped input, audio cut, lighting snap or late surface. That the world
  is split into worlds, shards or authorities is not a seam; a transfer that
  shows only in logs or tooling is no leak ("Learning that their world is
  sharded by mining logs isn't a 'leak'").
- Normal play conditions are a player's real setup: a fresh process on a bar
  device, each backend the device ships, the prewarmed mesh store a player's
  build ships, the first crossing after boot and the return. An empty store or
  a lowered budget is reported beside the acceptance and never is it.
- The cold-bake bar's minute covers what the boot's views demand; a tier a later
  view asks for is a cache miss, derived and counted, and a tour's whole bake is
  a trend beside the bar.

The seam ruling is read by
[the streaming and memory plan](../plans/streaming-and-memory.md)'s seam walk:
the debug world's crossings walked as a player takes them, with every counted
miss a failure.
