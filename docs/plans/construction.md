# Construction and terrain editing in play

Players build and dig in a running world. They snap authored modules together
on grids and sockets. They carve terrain away and fill it back in, and the
world's look, its contact and its other players see every change. This is
editor plan item E13 ([editor](editor.md)) grown into a feature of play. It
starts soon because the way edits reach the bake, the renderer and contact
shapes the performance and rendering work underway now (owner).

The owner's reference is the genre: the base building of underwater survival
games, where modules snap to a grid and to each other, and the terraforming of
planet-building games, where the ground is dug out and built up. Those words
illustrate the mechanics. Every piece is named for what it does, and every
concrete look, grid, brush and rule is `.puck` data in `worlds/standard/`, with
a neutral engine default.

## What done means

- **Placing.** A player picks an authored module, previews it as a ghost that
  snaps to a grid or to a socket on a placed module, and commits it. The
  authority refuses a placement that overlaps a body or breaks an authored
  rule. Undo and redo work, and the module has the same contact as a module
  the author placed.
- **Digging and filling.** A player carves a hole big enough to crawl through
  and fills one back. Every stroke is bounded, the contact matches what is
  drawn, and the authority refuses an edit that would close material through
  a player, unless an authored option says otherwise.
- **Everyone sees one world.** A remote seat sees, touches and undoes exactly
  what a local one does. Replay and reconnect rebuild the same geometry and
  contact. A refused edit changes nothing: no geometry, no contact, no cost and
  no undo depth.
- **The bars hold.** An edit shows in the next frames as a player expects, and
  a world with many edits holds the frame bar and the memory bar on each
  device. The time from an edit to its first correct presented frame and to
  correct contact is measured on the world's own route, under the quiet lease.
- **A lab first.** `worlds/debug/labs/construction.puck` holds one diggable
  wall, one snap-in plug, a module kit on a grid, and routes either side. The
  Moth plays it. What the lab writes by hand moves into the standard.

## What is settled

These rules come from the live-edit experiment the owner commissioned, checked
against the engine, and from the engine's own decisions.

- **One transaction, one store.** An edit is a mutation on the existing grant,
  command, document and journal path. There is no second terrain store and no
  second edit stream. An edit is quantized once, bounded before it takes
  effect, and committed once. A preview is seat-local.
- **Contact stays analytic.** Contact reads the analytic field, the one source
  for contact and meshing, never a rendering interpolation. A sampled
  publication is drawn but never touched (`SampledRegion.Contact` is false).
- **Building uses placements.** A module is an authored creation placed with
  the stock placement and its analytic collider, not a union of voxels. That
  keeps its sharp detail, its identity and its snapping.
- **A bake result is a cache.** A mesh job reads an immutable snapshot keyed by
  the ordered edit content and its bake inputs. A result whose key is stale
  after an undo, a restore or a reconnect never replaces newer geometry.
  Nothing derived goes into save or replay.
- **Incremental work is bounded by the edit, not the history.** Clamping a
  distance to a band commutes with the hard minimum and maximum of a cut or a
  fill. So once the band is sized for the farthest tap the bake reads, times
  the field's Lipschitz bound, a new stroke updates only the lattice pages its
  padded box overlaps, however many strokes came before. This holds for hard
  cuts and fills. A smooth or profiled blend, or an edit the bound cannot
  certify, takes the exact analytic path.
- **The cache lives in the bake's lattice.** A dirty-page cache is part of the
  sampled lattice the bake leap is rebuilding (per-axis splits and a sparse slot
  index, in [field programs](field-programs.md)), not a new store. Pages share
  one world-aligned lattice with one owner per sample and per crossing cell, and
  an edit invalidates the dependants on both sides of a seam. Transition cells
  between detail levels come only after same-level seams hold.
- **The ground keeps its layers.** An edit changes the shape by a delta held
  apart from the authored ground, and what a surface is for (a path's tread, a
  camp's floor) is its own channel, independent of the digging. Undoing the
  shape restores the ground and keeps the intent; covering a surface (snow,
  water) hides its look without erasing what it is for. This comes from a
  second experiment, a terrain-to-trail proof after
  [Moppe](https://github.com/mbrock/moppe/blob/9f497bd1d9e837c5d7e0ec18c2611a5491c9f62a/docs/trails.md).
- **An edit is checked before it commits.** An edit that must meet a bound
  (a grade, a reach, a support) is solved against its cut and fill limits
  first, and an infeasible one is refused with the world unchanged.
- **Levelling is one exact primitive.** Fitting a chain or a ring of heights
  inside per-point cut and fill intervals, with a slope limit on every step,
  is a bounded-difference problem. Relaxing the bounds twice in each direction
  decides it exactly in integers and yields a fitted profile, checked against
  an independent constraint-graph oracle in the terrain-to-trail proof
  (`TryGrade`). The same primitive levels a foundation on uneven ground, grades
  a ramp or a road, and fits stairs to a slope, so it goes into `Puck.Maths`
  with its law and is shared by every construction tool and the authored path
  generators.

## What is not yet known

- **What an edit costs today, end to end.** An author edit currently rebuilds
  whole categories: one prototype change rebuilt the world's solids, add-ons,
  population and input ([the wave](wave.md)). The first measurement is the
  stock path's time from edit to correct contact and to first correct
  presented frame, before any cache is built.
- **Whether a cache pays.** The experiment's isolated benchmark compared
  against replaying every stroke per page, not against the bake's
  interval-pruned path, and took no device timing. A cache lands only if it
  beats the stock path on matched runs (the same edits, camera, quality and
  starting state, run A/B/B/A) and moves the edit-to-presented time, not only
  the bake's own work.
- **Whether ground that is a height function gets its own product.** Every
  surface, open ground included, is contoured from a 3D lattice into a mesh
  ([streaming and memory](streaming-and-memory.md) rejects anything that assumes
  a height field). Ground that is a height function over a plane or a sphere
  could instead publish a 2D displacement grid that the GPU expands into
  vertices each frame: no contouring, a fraction of the memory, an edit that is
  a write to the grid and shows in a frame, and level-of-detail morphing that
  is exact. That is how open-world terrain has usually been drawn, with meshes
  only for overhangs and caves. The engine already holds the pieces:
  `SdfHeightField` (water's height reference) and the displaced-vertex path
  nets use (`SdfSheetDisplacement`). The general form is a choice the field
  makes for itself: an interval bound on the field's gradient proves where the
  ground is a height function, and only there does it take the grid, with the
  contoured mesh everywhere else, under one material, lighting and contact
  contract. The first reading (RTX 4070, D3D12, empty store, quiet): the moon
  package, almost all of it ground, bakes 780 groups into 50.8 million
  triangles in 91 s, against the whole debug world's 1,460 groups and 18.7
  million triangles in 71 s; nearly all the moon's slow-stage time is
  crossings (140 s summed) and contouring (92 s). In the debug world the ground
  is one creation (`gallery-grounds`), whose crossings stage alone takes 5.4 s.
  The research pass weighs this against Valheim-style height edits and
  Subnautica-style volume edits, with the memory those triangles hold.
- **What an edit reaches beyond its pages.** The page bound covers geometry,
  not the fields derived from it. In the terrain-to-trail proof, 628 changed
  ground cells changed 551 drainage edges, and a replanned route can move
  whole. Water, navigation and lighting each need their own answer to what an
  edit invalidates.
- **What an edit moved.** A committed edit could carry its signed volume
  (cut against fill) as a fact authored rules read, so the standard decides
  whether dug material enters an inventory. An exact fixed-point volume of an
  SDF delta needs a design; the bake lattice gives it only approximately.
- **The look of an edit.** Seams, thin detail and material at a cut are judged
  on a settled scene from every side.
- **Research.** Before the build, a research pass across model families, with
  citations, weighs the techniques: snapping grids and sockets, sparse brick
  and page maps, narrow-band distance editing, cross-level seams, and how
  shipped games in the genre bound edit cost and network them.

## Order

1. The research pass, and this page's open questions answered in it.
2. The lab with the stock path: placing modules, digging and filling through
   the authority, contact and undo, local and remote. Measure it.
3. The edit's own cost: the category-wide rebuild narrowed to what an edit
   changes.
4. The dirty-page cache in the bake's lattice, only if the matched runs earn
   it.
5. Integration into the gallery waits for the owner to say how.
