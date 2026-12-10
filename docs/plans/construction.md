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
- **A tile is refused only on its own field.** Each source tile (`WorldPlacementStamper.SourceTilesOf`) is emitted closed by a box, so refusal reads the padded final field, closing box included, and certifies tiles wholly empty or wholly solid apart from their caps. No certificate depends on another group's geometry, so no cache key carries a neighbour. A closing face shared with a sibling tile of the same creation is contoured at the tile's coarsest level with no relief refinement. It shows only when the sibling is not drawn, and the closing box stays so no crack opens at a tier boundary. Removing caps altogether waits for same-level seams on the per-axis lattice. Cuts an author makes between separate creations (the moon's octant sectors) cannot be proven buried, so such a partition is written as one creation the engine tiles.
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
- **Whether contact may read a compacted edit.** A long pile of overlapping
  strokes in one place makes analytic contact cost grow with the pile. Folding
  old strokes into fixed-point narrow-band bricks held as simulation state would
  bound it, but contact would then read a sampled grid, which "contact stays
  analytic" forbids. It is put to the owner only if the stroke-pile measurement
  below shows the analytic path breaching the tick.

## What the research found

A research pass in three model families (Claude, Codex and Gemini), each
reading this plan and the code, agreed on the following. Their sources are in
the commit that recorded this section.

- **Measure the shell and its closures before changing the producer.** The
  hollow is a surface of the shell. The bake also contours the box that
  closes each source tile. Use the bake's surface attribution to see how much
  time and geometry each consumes before judging the height-grid producer.
- **A tile chooses its producer.** Where an interval bound on the field's
  derivative along the chart's up direction (the plane's, or the sphere's
  radius) excludes zero, the zero set has at most one crossing per column. The tile
  can then be sampled column by column
  into a grid of heights drawn by displacing one shared grid on the GPU, with
  exact morphs between levels. Elsewhere it keeps the contoured lattice. Tiles
  keep their identity, residency and keys; contact stays on the analytic field.
  `SdfFieldEvaluator.ChartSlopeBounds` certifies the authored surface inside the
  tile's closing box. The bake report counts the certified tiles. The open risk
  is how often the enclosure stays tight through multiple octaves of noise.
- **One height-lattice mechanism.** `WorldFields`' height rows (networked fixed
  point, delivered as cell deltas), the water's `SdfHeightField` and ground grids
  each answer what height a surface has over a column, so they become one
  lattice with a hole mask. `SdfHeightField`'s baked column mesh goes, ending the
  wet and dry rekey. Its sampled publication and displaced-vertex plumbing stay.
- **One record of what an edit reaches; each consumer narrows its own set.** A
  placement or shape change today installs whole (`WorldInstallKind.Full`),
  rebuilding the population and input; the indirect lighting relights the whole
  box of a changed draw; and navigation rebakes its whole domain because a field collider
  cannot answer `IRegionalContactField.TryDifference`. One door installs a
  surface edit and publishes its padded box, dirty pages and certificate change,
  computed by one pure function on each trust side.
- **Edits travel as quantized operations; a joiner gets state, not history.**
  Shipped games hit the limits of replaying every edit (Teardown disables late
  join after many edits; Valheim replaced per-stroke modifiers). An edit is a
  quantized operation through the existing grant, journal and budget path; the
  seat predicts and the authority acknowledges; a joiner receives each page's
  folded state inside its disclosure window.
- **Snapping sends the attachment, not the pose:** a parent socket, a child
  socket and a rotation, or a grid cell, from which the authority derives the
  fixed-point pose.
- **An edit's volume is exact for a defined measure.** On a height grid it is
  the sum of height changes times cell area, exact in fixed point. In general it
  is a certified interval counted by interval subdivision, sampling only the
  cells the bounds cannot decide; rules credit its lower bound for a cut and
  charge its upper bound for a fill.
- **Rejected:** transition cells between detail levels (Transvoxel) and a
  shared octree across tiles, which tie a tile's mesh to its neighbours' levels;
  a global ring of edits that forgets old ones.

## Order

1. Contour sibling closing faces at the tile's coarsest tier while retaining
   fine exterior cells in the same mesh. Keep the closing box and certify
   burial from the tile's own field. Measure the cold bake on every machine.
2. The lab with the stock path: placing modules, digging and filling through
   the authority, contact and undo, local and remote. Measure edit to contact
   and edit to first correct frame, split by consumer. Its design follows.

   - **Sockets.** A creation row declares `sockets`: each a named frame in the
     creation (a point and a heading), a `kind` it plugs in as, the kinds it
     `accepts`, how many `turns` a module may take in it, and optional `cells`,
     a lattice of mounting points (a grid is one socket with cells). A socket
     cell holds one module. A socket's `clear` asks the authority to refuse a
     module that would meet a body or another mounted module (its parent and
     its own children apart: their mating is the author's). Every default
     refuses nothing and accepts nothing, so a creation without sockets is what
     it was.
   - **Placing is an attachment.** A placed module is an ordinary placement with
     its parent, its stock solid, and a `mount`: the parent's socket and cell,
     its own plug socket, and a turn. The seat sends `WorldMutation.Attach`
     with that row and no pose. The authority derives the pose in fixed point
     from the two sockets (`WorldSocketMount`) and writes it into the row; the
     validator refuses a mounted row whose pose is not its mount's, whose plug
     the socket does not accept, whose cell is outside the lattice or already
     held, or whose id is taken. An authored mounted row is posed the same way
     before admission (`WorldSocketMount.PoseMounted`), so a document names an
     attachment and never its pose. `Attach` is its own mutation kind so an
     admission row can grant building (`kindMask: "Attach"`) without granting
     authoring.
   - **The tool.** `build.place`, `build.cut` and `build.fill` choose a socket
     cell or a quantum cell from the seat's aim (the editor's aim and surface
     probes, or a point a script names with `at`) and submit the edit;
     `build.module`, `build.turn` and `build.brush` move what the seat holds,
     and `build.aim` echoes what the next edit would name. The standard's
     construction context binds them on two pages over the resting one. While a
     seat's page binds an editing verb, its view draws the target's lattice as
     the object grid about the mounting point or the stroke's centre, with the
     cursor ring at the brush's reach for a stroke. The
     projection carries a creation's sockets and dig, so a presentation-tier
     seat targets as the authority's own seats do.
   - **Digging is a stroke.** A creation row's `dig` makes it diggable: a
     quantum, a box the strokes stay inside, a list of brushes, the material cut
     faces and fills show, how many strokes it holds, and `clear`. The seat
     sends `WorldMutation.Stroke` (cut or fill, a cell of the quantum, a brush);
     the authority appends the brush as a generated shape after the authored
     ones (a subtraction for a cut, a union for a fill), so the authored ground
     is untouched and undo drops exactly the stroke. The creation reinstalls
     whole and rebakes; contact reads the new shapes analytically.
   - **One path.** Both kinds compose, validate, journal, undo, redo and reach a
     remote seat as every mutation does. A refused edit never reaches the
     journal, so it leaves no undo depth. Clearance takes the material an edit
     adds (a module's additive shapes, a fill's brush) as fixed-point oriented
     boxes and refuses the install when one meets an active body's collider
     volumes, where the socket or dig asks; it runs for a fresh edit and for an
     undo or redo that toggles one. The box bounds the shape, so clearance is
     conservative near a rounded module. The validator judges modules against
     each other with the same boxes (`WorldSocketMount.Overlaps`, through the
     placement spatial index): a module on a clear socket that sinks more than
     a millimetre into another is refused, and touching modules stand. A
     dig's bounds are met on the decimals the author wrote
     (`Puck.Maths.DecimalSpelling`), so a brush that meets a bound exactly
     stays inside it.
   - **The ghost.** A held module is drawn in its seat's view alone, where the
     authority would mount it: a rigid copy of the module's own template that
     no world holds (`WorldRigidAssets.SetPreviews`), posed by the authority's
     own derivation (`WorldSocketMount.TryMount`) and tinted by the world's
     `editor.preview`, in the refused tint when the seat may not edit or the
     module would meet another (`WorldSocketMount.Meets`, the validator's rule
     for one candidate row).
   - **Open.** A creation the rigid catalog cannot copy (an animated or
     inhabited one, an authored mesh) shows no ghost. The refused tint has not
     been seen in play. A cross-seat undo of the same creation is refused by
     the journal's row-conflict rule.
   - **The tool moves onto aims (the owner's ruling).** The C# tool answers the
     build tool's question (where what a seat holds would land, then place it as
     the seat's edit) by a path of its own: its choices live in presentation
     state no rule reads, and it edits from the client through its own queue.
     The standard's build tool (`worlds/standard/editor.puck`) already answers
     that question in Puck, with rules over aims (`aimPlace`, `aimMove`,
     `aimRemove`) and marks. Construction is rebuilt on those aims, with a
     socket rest, mount and dig effects, and its choices in Puck cells, so one
     build mechanism remains and its behaviour is Puck. The C# tool is then
     deleted: the `build.*` verbs of `WorldEditorCommandModule` and its
     `Construction` and `Pending` partials, `WorldEditorEditQueue`,
     `WorldBuildTargets`, the construction state in `WorldEditorSeats` and its
     part of `WorldFramePresenter.Editor`.
   - **Reused, not built.** The aim and surface probes of the editor, the seat
     contexts and binding pages of the standard, the grant kind masks, the
     generated names of `GeneratedName`, the creation canonicalizer and the one
     install door. Not built here: the surface-edit door, a reach record, height
     grids and a dirty-page cache (steps 3 to 5).
3. The surface-edit door and its one reach record, replacing the whole
   install for edits, with each consumer narrowed by it. Its design is
   [the change record](change-record.md): an edit is recorded once at the
   authority's install door and, on a client, as staged draw changes through
   the tables' one staging door, which the distant shadow map already reads by
   rectangles. The light, the edit's reach function and the authority's
   narrowed install are that plan's remaining steps.
4. The height-grid producer on certified tiles, merged with `WorldFields` and
   the water's height field, judged against the contoured bake at matched
   error.
5. The dirty-page cache in the bake's lattice, only if the matched runs earn
   it; then the stroke-pile measurement, which decides the contact question.
6. Integration into the gallery waits for the owner to say how.
