# Plans

This directory holds open work that remains to be scheduled. Current
architecture lives under `docs/architecture/`, and settled design choices live
in [the decision registers](../decisions/README.md).

- **[Open items](open-items.md)** is the queue: hand-off, ranked [Next](open-items.md#next),
  work [beside the queue](open-items.md#beside-the-queue) and
  [work packets](open-items.md#work-packets).
- **[The current wave](wave.md)** holds the active wave's goals and machine
  assignments.
- **[For the owner](owner.md)** holds only what waits on the owner's
  decision or review.
- **Topic plans** hold one programme's open work: its decisions still to
  build, its steps, and the check that closes each. A plan states what its
  steps depend on, never a rank among programmes, and never a second list of
  what is next. Finished plans are deleted once their durable facts move to
  `docs/decisions/` or `docs/architecture/`.
- **This page is the only index of the plans.** A new plan is added here in
  the change that creates it, and a finished one leaves in the change that
  deletes it.
- **A step id is unique within its plan.** Outside the plan, cite the plan's
  name or a link with the id.
- **A research round's reports are records, not plans.** They are snapshots
  with no step, queue or owner call, and they lose to the decision and the
  code. They live in a folder beside the plan they feed only while that plan
  has open steps. The change that closes the plan writes the sources its
  decision rests on into the decision and deletes the folder. A review of a
  memo is deleted once its findings are answered.

A plan's citations are evidence about the code they were written against;
recheck the code before scheduling work from them. A plan's research record,
where one exists, is the folder of the plan's own name beside it.

Every check runs on the live worlds: `worlds/gallery/gallery.puck`,
`worlds/official/official.puck`, `worlds/debug/debug.puck` and
`worlds/debug/labs/`. Prior art under `experimental/` is never compiled,
validated or booted ([port packet](open-items.md#port-the-experimental-worlds-missing-features)).

## State, language and rules

Decisions: [state and language](../decisions/state-and-language.md).

- [State and language](state-and-language.md): ceilings as prices, modules
  and the forcing world, records and pools, tests as worlds, the authoring
  consensus, ergonomic is optimal and the state review.
- [A body's state behind one write door](body-state-door.md): versioned body
  continuation sections and followers (step D5).
- [Disclosure](disclosure.md): a local screen drawing as its seats, the
  write transaction and its declarations-only door (D0–D3), writable scopes
  (D4–D7), the harness's remaining principals, the red team and the
  presentation side; its
  [withdrawal chokepoint](disclosure/withdrawal-chokepoint.md) closes what
  a revoked viewer was already shown, and
  [frame provenance](disclosure/frame-provenance.md) defers drawing one
  stream's scene for another session, by the owner's ruling, and holds how
  sharing returns.

## Worlds, federation and play

Decisions: [worlds and federation](../decisions/worlds-and-federation.md),
[play](../decisions/play.md), [companions](../decisions/companions.md).
Architecture: [worlds](../architecture/worlds.md).

- [A hosted world on a client](remote-content.md): content by pin, replicated
  machines, relayed windows, remote seat play, guests and what visitors can
  work.
- [A multi-seat client](multi-seat-client.md): 1–4 local seats joined to one
  remote authority sharing one world replica.
- [Replication and the wire](replication.md): generated codecs, fixed-point
  deltas, authored interest under byte budgets and checkpoint chunks.
- [The hub, player saves and the player menu](hub-and-saves.md): account saves,
  hub destination, menu, durable images and machine save RAM.
- [Companion custody protocol](companion-redesign.md): separation and shed,
  recall and release, lifetime, role drivers and the debug-world trip
  (steps 6 to 10), and the model that checks them.
- [Cross-world interaction](cross-world.md): articulated bodies across a
  seam, crossing pre-start, addressed actions, the mouse hole into the
  side-on world, orbits and celestial worlds, stars and simulation that
  follows attention.
- [The valley, the moons and the flight between](valley-and-moons.md): the
  bar a rebuilt valley meets, one real moon as its own package, exact frames,
  merged adjacency, atmosphere and flight, and the round trip at the frame
  bar.
- [Portals in play](portals-in-play.md): player-placed, moving, ray-followed
  and cross-world lease-backed portals, and the static portals' panels and way
  home; [the evidence page](portals-in-play/evidence.md)
  holds the code reading behind it.
- [The city](city.md): bustling MMO-scale city world (~2,000 citizens, 100
  vehicles, 500 lights) behind a gallery painting.
- [Play](play.md): remaining reference-game engineering, cross-authority party
  finder and MCP adapter.
- [Puck on the web and the phone](web-and-phone.md): card and board games as
  table worlds played from a browser, a phone and the engine alike, phone
  presentations, stations watching live tables and the companion app.
- [The toybox](toybox.md): stairs, rental stalls, the cartridge library, the
  flaw puzzle, the wonder key, the central tree and climbing.
- [Instrument and dance play](instrument-play.md): beat-judged bard play and
  dance combat; [pose clips, body parts and reach](instrument-play/pose-clips.md)
  is the design of its engine gaps.
- [The benchmark](benchmark.md): the route benchmark's remaining stages
  (windowed command, routes in the document, results panel, motion samples,
  exhibits route, displayed time, artifacts in motion, the fold) and the
  defects found beside them; the remote and four-seat routes gate stage 4.

## Rendering, residency and memory

Decisions: [rendering](../decisions/rendering.md),
[residency](../decisions/residency.md).

- [Rendering](rendering.md): the RTX 2060's frame, bake quality (the contour
  rule and true distance under a non-uniform scale), the colour conversion's
  remainder, temporal reconstruction, sky bodies, wallpaper-fold bounds and
  visibility observations; [the temporal stability study](rendering/temporal-study.md)
  compares how three open WebGPU projects keep a probe-lit, jittered image
  stable.
- [The tolerance and its measure](tolerance.md): the counts a quality table
  still authors that a view's tolerance should decide, what the measure against
  the reference has judged, and what it does not yet read.
- [The GPU frame's budget](frame-budget.md): the per-pixel pipeline on the
  RTX 4070: the views chain, the tiles a still view holds, holding in motion,
  light walks, probe caches and what is left of the frame's architecture.
- [The system map](system-map.md): where two CPU-side systems answer the same
  question (what changed, what is near, what a surface is, what work costs,
  whether something is settled), each judged from the code, with the merges
  and fixes in order; [engine duplicates](system-map/engine-duplicates.md)
  does the same outside the GPU, the world and rendering.
- [Presentation residency](residency.md): one delivered scene a device for
  every seat, window and sky that may read it, the invariants and the doors
  that enforce them, one draw decision for replacement and refusal, and the
  live readings that close the redesign.
- [Streaming and memory](streaming-and-memory.md): one memory account,
  residency staged by demand, floors and eviction, sparse backing, lighting on
  the same demand, areas and tiles, and each device's memory bar; its research
  round is [shipped MMO streaming](streaming-and-memory/mmo-streaming.md),
  [GPU streaming with feedback](streaming-and-memory/gpu-streaming.md),
  [device budgets](streaming-and-memory/device-budgets.md) and
  [Puck's own residency code](streaming-and-memory/puck-today.md).
- [Bake memory](bake-memory.md): the readings that judge the bake's
  authoring pool on each machine, and the work it left open (parked copies,
  the contour's lists and chunks, the audit's tasks, slots as regions).
- [Visibility and submission](visibility.md): retained instances, incremental
  updates and shared multi-view work.
- [Virtual geometry](virtual-geometry.md): one error budget along one chain of
  rungs, member boxes, occlusion-aware rate floors, proxies and parents,
  cascade clusters and glass levels.
- [Arrival work proportional to change](arrival-proportional.md): stable draw
  rows, top-level trace scene and incremental hand-over.
- [Field programs](field-programs.md): generated SDF readers from one op
  definition and bake-kernel cost; its research is
  [the kernel measurement](field-programs/research-measure.md),
  [where the bake's wall time goes](field-programs/research-bake-time.md),
  [the op catalogue](field-programs/research-ops.md),
  [the graph](field-programs/research-graph.md) and
  [elsewhere](field-programs/research-elsewhere.md).
- [Illumination](illumination.md): a display's light in the volume, the
  direct light remainder, lighting proportional to change, bitmask AO, lights,
  screens and area emitters, cel shading and what the GPU probe trace still
  owes;
  [the settle-time record](illumination/research-settle-time.md) measures how
  long lighting takes to settle.
- [Probe lighting](probe-lighting.md): what the probe volume's rebuilt
  scheduler still owes: three checks read in a World, its merges into the
  change record and the light grid, two unbounded waits, the device path's
  copies and the reader defects a review found.
- [Transmission and self-shadow](transmission.md): wrapped-material self-shadow
  via per-cascade-texel body identity.
- [Author shaders](author-shaders.md): `.puck` `shade` programs, background
  specialization and smooth curvature; its research record is
  [in `author-shaders/`](author-shaders/README.md).
- [Ink](ink.md): per-view edge signals, authored ink phase and temporal lock;
  its research is [line art in shipped games](ink/research-shipped.md),
  [GPU edges and authored ink](ink/research-gpu.md) and
  [ink from the field](ink/research-field.md).
- [The terrain pass](terrain-pass.md): terrain relief, certified contact on
  drawn relief, terrain materials, haze and far shadows;
  [the relief mask design](terrain-pass/relief-mask-design.md) holds the mask's
  steps.
- [The water feature](water.md): engine gaps (depth over the bed, a moving
  cutter, the particle pool), the hydrology lab, its definition of done and
  its lanes.
- [The waystation lab](waystation.md): rain over a small place at night
  (generated particles, shelter, coatings, sound), its look and
  frame steps, and where each engine gap it met lives.
- [The highland lab](highland.md): procedural terrain, ground cover, scatter
  and paths in one upland basin; its look and its frame bar.

## Runtime, delivery and machines

Decisions: [runtime and delivery](../decisions/runtime-and-delivery.md),
[machines and cartridges](../decisions/machines-and-cartridges.md).

- [The engine job system](engine-job-system.md): frame-thread readings, the
  pool and its channels, bounded waits, tick partitions, GI as jobs and
  per-job scratch.
- [Iteration](iteration.md): edit-to-frame loops, incremental reload/bake and
  warm pipeline caching; [the authoring loop memo](iteration/authoring-loop.md)
  holds its build order, and [gallery pair sessions](iteration/gallery-pair.md)
  how the owner and the lead tune a place's looks together.
- [Code size](code-size.md): generator replacements for duplicated families
  and keeping source size falling.
- [Runtime and delivery](runtime-and-delivery.md): asset packages, the player
  channel and its mesh cache sets, deployment, the launcher and CI, the ROM
  ledger, compiled worlds, the presentation view and release rollback.
- [Machines and cartridges](machines-and-cartridges.md): hosted machines under
  screens, authored cartridges, and machines as authored logic.
- [Humble Gaming Deck](humble-gaming-deck.md): NES/Famicom core, shared-layer
  needs and accuracy target.

## Authoring, UI and the editor

Decisions: [UI](../decisions/ui.md),
[input channels](../decisions/input-channels.md).

- [The UI overhaul](ui.md): one retained UI tree for worlds, engine surfaces,
  mods and diegetic screens.
- [Modeling authoring](modeling-authoring.md): compiler-lowered modeling
  constructs awaiting owner review.
- [Editor](editor.md): in-world editing, live `.puck` console expressions and
  debugger tools.
- [The change record](change-record.md): the indirect light reading the box
  door, an edit's reach as one function, and the authority's install narrowed
  to what an edit changed.
- [Construction](construction.md): building on grids and sockets, digging and
  filling terrain in play, and what an edit costs the bake, renderer and
  contact.
