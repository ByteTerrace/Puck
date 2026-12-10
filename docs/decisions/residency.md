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
[engine job system](../plans/open-items.md#engine-job-system), which owns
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
