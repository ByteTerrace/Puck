# The water feature

Builds the water feature lab (`worlds/debug/labs/`, standard imports only, carrying forward the hydrology arc from prior-art `experimental/debug-world/water*.puck`: glacial melt, waterfall, river, pool, reservoir/aquifer, evaporation and weather). Built: glass medium scatter/contact and two-interface glass shading (`SdfGlass`, `sdfGlassLitAt`, W1), advected flow layers (`SdfFlow`, `sdfApplyFlow`, W2), and hydrology lattices in `worlds/standard/`.

## What the owner asked for

The owner's words, verbatim:

- "A lake at the top of the caldera somewhere that is fed by a melting
  glacier, with waterfall that feeds the river. This glacier should finish
  melting after 3 hours of real-world time." The melt style was left to the
  lead, who chose a tapered melt whose remaining volume is (1 − t/T)³, where
  t is the time since the melt began and T is the three hours.
- "The river should drain into an underground aquifer/reservoir system that
  eventually fills up and then allows the river level to rise. The falls run
  dry but the river reaches a homeostasis."
- "The water is meant to stress the engine a bit: visually, architecturally,
  performance, etc."

The art direction is [valley and gallery](../game/art/valley-and-gallery.md)
and the water's own target is the
[caldera water pack](../game/art/caldera-water-pack/README.md): six panels and
a stage table ("The visible melt") that this plan's acceptance reads against.

## Open engine gaps (before look sculpting)

Gap numbers name rows of [the engine gaps](open-items.md#the-engine-gaps).

- **Gap 5 — Depth-over-bed water response:** `sdfGlassThicknessAt` uses view-ray path length alone with one scatter colour and coefficient, flattening shallow banks and hiding submerged stones. First compare the same sloping bed overhead vs grazing angle to separate path-length haze from material response, then expose bed depth if needed.
- **Gap 15 — Presentation particle pool (W3):** build a generic GPU presentation particle pool for waterfall spray, plunge splashes and foam rings/streaks.
- **Gap 8 — Moving cutter with relief:** allow a retreating glacier cut on a relieved creation without shrinking the whole creation ([the design](#gap-8-a-cutter-that-moves-against-the-surface-it-cuts); [bake detail](open-items.md#bake-detail)).
- **Gaps 1 and 4 — Terrain spacing and relief masks:** close remaining relief-mask wavelength/GPU steps in [the terrain pass](terrain-pass.md#open-order-of-work).

## Gap 8: a cutter that moves against the surface it cuts

A cutter is a shape that removes material: a subtraction, or an intersection,
in the creation's field (`SdfBoundAlgebra.Carves`). The gap is a cutter whose
motion differs from the surface it cuts: a glacier's front walking up its ice,
a door carved into rock that opens, erosion eating a bank. This section says
what blocks it in the code, then designs a fix that re-bakes only the part of
the surface the cutter actually reaches, and resolves the conflict with step 5.

### What the gap is in the code

The gap was first written up as a glacier that melts by sinking and carries
no relief. Neither holds today. The glacier is the standard
template `glacierMass` (`worlds/standard/water.puck`), placed by
`experimental/debug-world/water-scenery.puck` (prior art). Its ice is rounded serac blocks and snow
caps with swept crevasses cut out of them, and it shrinks by
`sizeBy: state.glacierLength` about its head, so the toe retreats as the whole
creation scales. Relief on a creation that moves as a whole already works: the
pooled emitter bakes such a creation as one composed field in the root's units
(`WorldPlacementStamper.EmitRootSurface`). The look critic rejected that
shrink, because it reads as an object shrinking, not ice wasting back. Ice that
wastes back needs a cut that moves up the ice. Two restrictions stopped that;
G1 lifted the second, and the first is G2's.

1. **A moving cutter turns off relief.** `CreationMotionPlan` throws when a
   creation has `noise` and any shape moves independently ("Noise relief
   requires every shape to ride the creation root; independently moving parts
   cannot share its field."), and the world validator refuses the same document
   (PUCK030). A probe (a relieved box with a sphere cutter sliding through it)
   gives, under `puck compile --validate`:

   ```text
   error PUCK030: prototypes[507].doc.noise requires motion of the creation as a whole — frames, shape drivers or effectors that move its parts cannot share one relief field.
   ```

2. **A moving cutter kept the cut it made at rest.** A hard subtraction has
   no continuous share between its two sides, so its envelope was refused and
   the group split by motion owner, each partition borrowing the cutter at
   rest. G1 made such a cutter an operand of its group (below); the same probe
   without relief now validates with this warning:

   ```text
   warning PUCK122: prototypes[507].doc.shapes[1].blend: creation 'gap8-slab' joins shape 'cutter' to group 1's shape 'ice' by Subtraction: cutter 'cutter' moves alone and cuts as an operand; the group bakes again each time it moves a step of the group's tier cell, so the cut trails it by at most one step, and contact still reads the cut at rest.
   ```

Two things the gap entry named are not the cause:

- **A static group that reads a moving slot.** Such a group exists in the
  geometry (`SdfMeshGeometryBuilder.ReadsSlots`), but it is planned again only
  when a new program arrives (`SdfMeshPathBake.Restart`), never as the slot
  moves.
- **The slide cap.** A slide's amplitude is capped at four creation units
  (`ShapeSlideDocument.MaxAmplitude`) because a slide past it would leave the
  placement's render bound. A `linear` wave on a `state.<row>` driver already
  reaches any distance through the driver's cadence, so the cap is an authoring
  nuisance. It also has no reason to apply to a cutter: a cut never grows the
  surface it cuts.

The proportional answer matters because the glacier is one group. A CPU bake
of it (`puck mesh audit --cpu --world worlds/debug/debug.puck --prototype
glacier --tier 6`) plans one dynamic, unchunked group and reports about 5.3
million samples and 262,000 triangles at the 64 mm tier, the tier a view from
the valley floor asks for. Re-baking that whole group every time a cutter
moves one cell would cost as much as baking the glacier from scratch, each
time.

### Options

| Option | Why not, or why |
|---|---|
| Bind the cutter's position to state, so each write rebuilds the document | A program rebuild per state write, and every group the cutter's program touches bakes whole again. Rejected |
| Rebake when the pose holds still (the settle rebake) | A retreat never holds still, so it never rebakes. Rejected |
| Skin the cut face to the cutter's slot | A hard cut has no share to blend by. The cut face would ride the cutter while its rim stays on the ice, so it stretches. Rejected |
| Splice re-contoured cells into the old mesh | The contour is not local: refinement budgets the whole group (`SdfSampledLattice.Refine`), planar regions grow across it (`SdfMeshPlanarMerge`) and collapse orders it globally (`SdfMeshCollapse`). Rejected |
| The cutter as an input of the surface's group, the group re-planned when the input moves (G1) | Correct and simple, and reuses the bake's existing re-plan of a moved input. On its own it re-bakes the whole group per step. Kept as the first step |
| G1 over source tiles, with each tile keyed by the cutter only where the cutter reaches it (G3) | Work follows the change: only the tiles the cutter's reach meets bake again. Recommended |

### The design

**A moving cutter becomes an operand of the surface's group.** An operand is a
cutter that rides its own motion owner's slot inside the group of the surface
it cuts. The group's field is the surface with the cutter where the cutter is
now, so a bake of the group is a correct bake of the carved surface. An operand
is not a skin member: no vertex rides it, and the group's mesh is drawn rigid
in the group's own frame. Every vertex of the cut face lies on the surface's
owner, so the cut face stays still while the cutter moves; only a new bake
moves it. As built (G1):

- `CreationMotion.OperandShapes` classifies an owner as an operand owner when
  every shape it carries cuts (`SdfBoundAlgebra.Carves`); the creation root
  never is. An operand owner still gets a slot. Its pairs neither skin nor
  crease (`CreationMovingBlend.Operand`), and PUCK122 reports the cutter as an
  operand. It is emitted inside the group that holds the surface, on its own
  slot; in a partitioned group every partition takes it there
  (`CreationMotionPlan.Borrows`), and an authored group left holding operands
  alone emits nothing (`CreationMotionPlan.HoldsSurface`). Relief still
  refuses it: that is G2.
- A group an operand cuts carries no skin. It bakes in the slot of its one
  surface owner (`CreationMotionPlan.TryCutSlot`), and a group holding more
  than one owner's surfaces beside an operand is partitioned by owner
  (`CreationMotion.SharedOperandGroups`), so a smooth seam there creases.
  `SdfMeshBakeGroup.Seal` refuses a group that reads an operand beside a skin
  member, the one door every planned group passes.
- The emitter declares each operand on the instance
  (`SdfInstanceRange.Operands`, one `SdfInstancePart` an operand shape: its box
  in its slot's frame), which needs no kernel change, since the bake kernel
  already samples any slot through the group's pose rows.
- `SdfMeshGeometryBuilder` is the one door. It hashes an operand slot's offset
  as each instruction is appended, and once the group's tier is known
  (`SdfMeshGeometryBuilder.AppendOperands`, called by the seal) its pose,
  relative to the group's own frame and snapped to the group's step, in the
  geometry and its form alike. It keeps that snapped pose with the poses the
  bake samples through. A rest-skin group (`RestPoseSkin`) freezes its member
  slots at the identity but never an operand slot.

The invariant: **a group's mesh is a function of its geometry, and an operand's
snapped pose is part of that geometry.** It is enforced in two places that
already exist. The geometry builder is the only place a pose enters the hash,
and the bake samples a group only through the pose rows its geometry wrote
(`SdfMeshBakeGroup.PoseRows`), never the frame's live transforms. A new caller
cannot get around either, because no other path feeds a pose to the bake
kernel. The guarantee stops at the step: a mesh shows the cut at the snapped
pose, up to one step behind the cutter.

**The step is the group's tier cell.** An operand's position snaps to the
group's tier cell (`SdfMeshTier.Cell` of the group's `Tier`). Its orientation
snaps to the angle that moves the farthest corner of the cutter's box by one
such cell about the cutter's own origin. A group drawn at its demanded tier
already carries an error under half a display pixel at the nearest demand
point (`SdfMeshTier.PixelShare`), so a swap between two steps moves the surface
by no more than the error the bake already accepts there. This is the seamless
guarantee, and it holds while the bake keeps up: while the cutter moves less
than one step in the time a re-carve takes to land. A cutter faster than that
lands its newest pose each time, a larger jump. The library's
`sdf.mesh-inputs` counters (`SdfMeshInputs`) count both cases: each operand
re-plan (`sdf.mesh-inputs.operand`), and each plan that replaced a waiting
successor (`sdf.mesh-inputs.coalesced`), so a reading shows when the bake falls
behind.

**Which changes re-bake.** The bake re-plans a group when a frame input its
geometry read has moved, through one door (`SdfMeshPathBake.Revisit`): a
sampled field's snapshot, and an operand's pose. It visits only the groups that
read one (`m_inputReaders`), keeps one bake in flight per group, and holds the
newest plan as the group's successor until that bake lands (`Promote`,
`Succeed`):

- Each frame, for each group that reads an operand, it snaps the operand's
  current relative pose at the group's step and compares it with the pose the
  geometry hashed (`SdfMeshGeometryBuilder.OperandsMatch`). The cost is one
  snap and compare an operand a frame, and none for any other group; a frame
  whose sampled set stands visits only these groups.
- A group whose operand moved a step is planned again
  (`SdfMeshBakeGroup.Refresh`) and placed through `Succeed`, or held as the
  successor of a bake still in flight, exactly as a resampled group is. A group
  whose successor already holds the frame's inputs is not planned again.

The same door can later admit the other inputs the geometry already hashes but
the bake never revisits: the lanes a lane erosion (`SdfOp.LaneErode`) or a
morph reads (`SdfMeshGeometryBuilder.AppendLanes`). That would let `erode` show
state live, which [sdf-authoring](../../.claude/skills/sdf-authoring/SKILL.md#scope-and-motion)
says it cannot. It is listed as step G6, not built with G1.

**Work proportional to the change: source tiles and reach-clipped keys.** G1
re-bakes the whole group per step, and the glacier is one large group. The
unit that divides a large group already has a design:
[the source tile and its seam rule](streaming-and-memory.md#the-source-tile-and-its-seam-rule).
A placement declares a tile size, and the emitter writes one instance per tile,
the field cut by the tile's box grown by an overlap. Each tile is an ordinary
group and a closed surface whose closing face lies inside its neighbour, so
neighbours at different tiers or different steps overlap and never open a
hole. G3 builds that unit (it is not built yet; the streaming plan's step 10
then reuses it for terrain) for both emitters: the static stamper, as the
streaming plan describes, and the pooled root surface
(`WorldPlacementStamper.EmitRootSurface`), where each tile is a dynamic
instance that bakes separately on the root's slot. A tile holds only the shapes
whose box (`CreationStampEmitter.ShapeStampBox`), grown by their blend's reach
and the relief's amplitude, meets the tile's box.

A cutter that moves must stay in every tile it can reach, so its instructions
are in many tiles, and a plain pose key would re-bake all of them on every
step. The key is therefore clipped to the operand's reach:

- The operand's reach box is its box at the snapped pose, grown by its blend's
  growth (`SdfBoundAlgebra.Growth`) and smooth radius, the relief's amplitude
  (`CreationNoiseDocument.Amplitude`), and the distance at which a changed
  sample can still change the contour at the tile's tier: a fixed number of
  final cells and the gradient taps' spacing
  (`SdfMeshBakeRequest.TapSpacing`), which G3 derives from the contour's
  tests.
- The geometry hashes the operand's snapped pose only when that reach box
  meets the group's box. Otherwise it hashes "absent", so a tile the cutter
  does not reach keeps its key, and its mesh, as the cutter moves elsewhere.

The invariant: **in a tile the operand's reach misses, the field the bake reads
is the same at every pose the operand can take outside it.** For a
subtraction, the field changes only where the cutter is nearer than the
surface. Outside the cutter, signs never change. Inside the solid, a value can
rise toward zero, but only to minus the distance to the cutter, so a sample
farther than the reach keeps its sign and stays above every threshold the
contour reads by magnitude. This argument is not checked in code. G3's first
check measures it: bake one tile with the operand at two poses outside its
reach and compare the meshes. The guarantee stops at an intersection operand,
whose field changes everywhere outside it, so every tile is in its reach.

**How the swap stays clean.** A re-carved group is placed through the existing
replacement path. The old mesh keeps drawing while the new one bakes
(`SdfMeshPathBake.ShowReplaced`). The new mesh lands beside it in the mesh
region before any draw names it (`SdfWorldTables.NameMeshesAhead`), and the
draws move only once every piece stands (`SdfWorldTables.MeshStands`), with a
wave of replacements handing over together (`SdfMeshTier.HandFrames`). So no
frame draws a hole or a missing group. Between two tiles, one may show step n
while its neighbour shows step n+1. The overlap rule keeps that seam closed,
and the step between them is at most one step plus the two tiles' own errors,
which is the seam rule's own bound.

**Contact.** Contact never reads a baked mesh, so no swap disturbs it. It reads
the authored field (`CreationStampEmitter.EmitContact`), which today emits
every shape at its authored pose. The glacier is not solid, so it needs
nothing. A solid placement whose cutter moves (the door carved into rock)
collides with the rest cut today and still would after G1, which is silently
wrong. Step G5 closes that the way `sizeBy` already works. An operand whose pose
is a pure function of authority state (a `state.<row>` driver with a `linear`
or curve wave, and no `dynamics`, weight or blend time) is sampled by the
authority at the tick in fixed point, published in the tick's snapshot as the
solid's sampled size is (`WorldColliderSet.RefreshAttached`,
`WorldSnapshot.SolidScales`), and read by both contact and the draw. The drawn
cut then trails contact by at most one step plus the re-carve's landing time.
An operand driven by presentation (time, travel, a driver with dynamics) never
enters contact; on a solid placement PUCK122 says the cut collides at rest.

**Relief.** An operand owner composes one field per bake, so relief no longer
needs every shape to ride the root. G2 narrows the refusal in
`CreationMotionPlan` and the validator (PUCK030) to owners that are not operand
owners, and the relief then covers the cut face as it covers the rest of the
ice. Relief across a skinned or creased group stays refused, because each
partition or skin pose would draw a different relief at the seam.

**Determinism and cost.** Everything here is presentation: the cutter's pose
comes from a presentation driver and the meshes are caches keyed by their
inputs. The code change changes the bake identity once, through the bake's code
closure (`SdfMeshBakeClosure`). After that, a geometry's key moves only with the
operand's snapped pose, and no recorded hash or file is involved. The cost of a
change is:

- per frame, one snap and compare for each group that reads an operand;
- per step, a bake of each tile the operand's reach meets, at that tile's tier;
- at most one bake in flight and one successor per group, so a cutter that
  moves faster than its bakes land costs no more bakes, only a larger jump.

The bound: re-carves of a tile in a second are at most the cutter's speed over
the step, and never more than its bakes can land. For the glacier at
`water.speed 60` the front moves about 0.5 m a second against a 64 mm step,
about eight steps a second for each tile the front touches. Whether its tiles
land that fast is a measurement for the lead's quiet window (below).

### Relation to step 5: the settle rebake

The settle rebake waited for a skinned group's members to hold still away
from their baked pose, a rule wrong for an operand, which may never hold
still, and its watch was empty once every pooled skin baked at rest. G1
deleted it with its counters, its globally snapped poses, its one-slot plan
and the group state only it read. The replacement path (`StartReplacement`,
`FinishReplacements`) remains the tiers' alone, and the bake's ticket
transition is `SdfMeshPathBake.MoveTicket`. Step 5 keeps only its cost window.

### Steps, each with its check

- **G1. Operands, re-planned as frame inputs; the settle rebake deleted.**
  Built (the design above; the probe, validator and audit figures are in its
  commit). Its last check is a running World: `world.counters sdf.mesh-inputs`
  counts `sdf.mesh-inputs.operand` re-plans while a cutter moves (the gallery's
  `motion-carve`, or the probe placed in the debug world), and no
  `sdf.mesh-settle` source remains.
- **G2. Relief with operands.** Check: the probe with relief validates with
  no PUCK030, and `puck mesh preview` of it shows the relief on the cut face.
- **G3. Source tiles and reach-clipped keys**, for the static stamper and the
  pooled root surface. Checks: one tile baked with the operand at two poses
  outside its reach gives equal geometry keys and identical mesh bytes (the
  reach is widened until it does, and the number of cells it takes is
  recorded in the commit); `puck mesh audit` over every tile group of the
  glacier reads no open and no non-manifold edge, and neighbours overlap by
  the margin; with the cutter moving, the bake's start lines name only the
  tiles its reach meets.
- **G4. The proof exhibit: the glacier retreating by a cut.** `glacierMass`
  drops `sizeBy` and gains a retreat cutter, a rounded mass whose face is the
  retreat front, sliding up the trough by `state.glacierLength`, and the
  glacier's placement declares a tile size. The look is the authors': the
  front's shape, and whether a second operand thins the ice. Check (a
  verification request for the lead): with `water.speed 60`, presented bursts
  from the valley floor and from the lake shore show the toe wasting back up
  the trough with relief on the cut face, and no visible pop at the front;
  `world.counters` shows re-carves only on the tiles at the front.
- **G5. Contact for state-posed operands on solid placements** (with the
  physics skill). Check: a probe of a door cut into a solid block, its cutter
  driven by a state row; `body.where` walks through the opening after the
  state write, the sweep is refused at the old wall position, and
  `puck test --reproduce` agrees on two runs.
- **G6. Lanes as frame inputs.** A lane erosion and a morph re-plan their
  groups when the lanes they read move. Check: a part that erodes by a state
  lane shows its new erosion without a program rebuild.

G1, G2, G3 and G4 run in that order. G5 and G6 each need only G1. The lead's
quiet-window measurement for G4: at `water.speed 60`, the re-carve latency of
a front tile (start to hand-over) and the front's lag behind the cutter,
before and after G3, on Direct3D 12 and Vulkan.

## Mechanisms still to build

### W3. The presentation particle pool

Not built. The weather decision
([particles are shared presentation state](../decisions/engine-design.md#weather-is-a-regions-composition-of-generic-pieces))
fixes the shape and the research record below settles the collider.

**Outcome.** A region-owned GPU pool: a compute step recorded before `views`
in the root chain at the presented tick's fixed rate over a budget-sized
capacity, emitters as authored shapes (the `SdfPaintShape` packing, a rate
and a seed), motion as generic authored primitives (a flow vector or the W2
field row, gravity, drag, a collision response against a sampled brick, age,
size and colour over age), and a draw of instanced quads through the mesh
vertex stage's counted indirect draw and a fragment of its own, split by the
nearest glass front face's distance (`sdfGlassFrontDistanceOf`, the front
words the glass tiles pass resolves from the layer list's first entry). The brick is derived from the bake's lattices
for the region's static draws, never a second bake; the step's length is
bounded by the brick's cell. The standard authors `impactSplash`;
`impactSpray` stays the cloud volume.

**Invariant and enforcement.** The pool's state is a function of the
document, the presented tick and the seed, and nothing in simulation reads
it: the step reads only the per-frame table the host packs and the brick,
with the seed hashed per particle (`sdfPcg3d`) and no wall clock; the pool
lives in `Puck.SdfVm` with no path into the state mirror, as the volumes do.

**Reuse, no second mechanism.** The mesh vertex stage and counted indirect
draw; the glass front face's distance for the split; `SdfPaintShape` and `evaluateShape`;
the volumes' per-frame table packing (`PackVolumes`); `sdfSampledRegion` for
the brick's read; `GpuRegion` for the pool's buffers; the residency's byte
budget for capacity.

**Constraints from the open renderers read for it** (Wicked's emitted
particles, Godot's particle storage and collision), which the lane keeps:

- *One simulation, work per view.* The pool steps once; visibility, billboard
  basis, depth keys and transparent drawing belong to each demanding view, so
  sorting once in the root camera's order is wrong through a portal. Additive
  sprites need no depth order and conventional alpha does, so the material's
  needed ordering is measured before a sorter is chosen, and Puck's selection
  and scan machinery is reused where it applies.
- *Collision is not camera depth.* Colliding against the previous frame's
  depth is cheap and camera-dependent: turning a camera away from a collider
  must not change the shared trajectory. The brick is the collider, and a
  sampled brick is an approximation: swept travel and thin surfaces are checked
  for tunnelling, since a voxel-sized endpoint step alone certifies nothing.
- *A sprite crossing the glass's front face* is classified per fragment, never
  by its emitter's centre: particles behind the glass are in the glass's input
  and those in front compose after it.
- *Overload is authored and observable.* A fixed-step catch-up is bounded by
  the presented tick and the settled-capture contract, never by a wall-time
  clamp.
- *Cost is counted before it is timed:* pool bytes per capacity slot, stepped
  particles times catch-up steps times collider taps, sort and compaction
  scratch per simultaneous view, and covered sprite pixels times overdraw, each
  its own counter. Capacity alone bounds no fill rate.

**Order.** (1) The pool, the table, the step with gravity and age, the quad
draw after `views`, no collision; the splash. (2) The brick derivation and the
collision response. (3) The glass-target split. (4) The W2 field row as a
force; the forest leaves.

**Checks.** A presented burst at the plunge basin shows the splash with
`gpu.draws` counting the one indirect draw and `world.counters gpu` the pool's
step as one dispatch; the counts in the budget table; a particle dropped on
the basin's steps rests on them; one behind the pool's surface refracts.

### W2's field source

Not built. The flow vector read from a field row the state system owns: a
`field` lattice row the author writes, or a derived row the hydrology's
`FieldLattice.StepFlow` publishes as its per-cell transfer (the `m_flowDelta`
it computes and discards today), sampled by the layer through a sampled field
from the frame's sampled table (`sdfFrameSampled`). **Invariant.** As W2's:
the row is state, so the image stays a function of the document and the tick.
**Check.** The river bends around the bridge's piers with no authored comb in
a presented burst; `world.fields` shows the derived row.

### W4b. A bounded screen-space march on glass

Not built; a measured enhancement after the lanes above: a few taps along
the reflected ray against the visibility record's depth for the near
geometry a probe blurs (the bridge, the pavilion), falling back to the probe
gather, at a tap count the material authors. Lands only when a capture at
the pool shows the bridge's reflection worth its taps on the 4070 and the
count holds on the Deck.

### Eye inside a medium

Built for a single closed glass solid in W1 above: when a ray starts inside
glass, back faces leave a positive winding in the glass pass's signed distance
sums, each interval clips against the opaque hit so submerged beds still
receive per-ray absorption, and a single homogeneous starting medium scatters
light along the first segment. Knowing the eye is inside such a body is one
field query for a view, and colouring the picture is not enough: two rays
from the same eye leave the water at different distances, and one may reach
the bottom first, which is why each ray is cut at its own surface or exit.

**Check.** With the eye under water, test two overlapping media and a
continuous crossing of the waterline, verifying no pop at the boundary and
colour that deepens with the length of water each ray crosses.

## Open lab and measurement work

1. **Visual elements first:** concept pack (`docs/game/art/`) and standard-package materials for snow, rain, water and ice at the visual bar by day and night.
2. **Hydrology loop in the lab:** rebuild the glacier/lake, falls ribbon with wet-rock lane, stone-lined pool and readable glass reservoir chamber in `worlds/debug/labs/`, then connect melt -> fall -> evaporation -> weather.
3. **Quiet-window GPU check:** measure glass pass GPU timing and register count against `views` (`world.gpu-timing`).
4. **Deferred:** live-arena stage checkpoint verb (D1) if a second long-arc feature needs snapshot jumps; optional field-driven flow velocity (W2b) and bounded screen-space glass reflections (W4b) gated by captures.

## Definition of done

The build is held to this section. Each criterion is checked by a capture, a
counter or a state reading named here, never by watching the arc in real time.

### The arc's proof is a scenario

The simulation half of done is the claims below, read by running
`puck test experimental/debug-world/water-arc-tests.puck` (prior art, no longer run) and `puck test worlds/debug/water-chain-tests.puck`,
with `--reproduce` showing two runs agree. The scenarios are the instrument
that reads the claims, not a gate: a deliberate correction to the chain
re-records what it changes. The claims, each read from a probe at a
simulated milestone (`worlds/debug/water-arc.puck` holds the probes):

| Milestone (simulated) | Claim | Probe |
|---|---|---|
| t = 0 (tick 30) | glacier = 1 within 0.01; falls at the melt's peak (over 0.95) | `glacierAt[0]`, `fallsAt[0]` |
| t = T/8 … 7T/8 | glacier = (1 − t/T)³ within 0.01 (0.670, 0.422, 0.244, 0.125, 0.053, 0.016, 0.002); `fallsFlow` = (1 − t/T)² within 0.03, and running at 7T/8 | `glacierAt[1..7]`, `fallsAt[1..7]` |
| every milestone | the lake within a few centimetres of its sill (over 0.399 m of water, under 0.5 while the melt is near its peak) and on it (under 0.401) from T | `lakeAt[0..11]` |
| t = T | glacier exactly 0 | `glacierAt[8]` |
| t = T and after | falls dry (`fallsFlow` < 0.01), the first reading after T a quarter hour on | `fallsAt[8..11]` |
| over the melt | aquifer rises monotonically at the eighths to 5T/8 and is full (`aquiferFill` ≥ 0.95) by 3T/4, while the falls still run | `aquiferAt[0..6]`, `fallsAt[7]` |
| after the fill | the river rises past the head the aquifer holds (`riverDepth` over 0.6, the river bed's 1 m below the aquifer's 1.6) and is settled: drift under 0.005 m over the quarter hours ending at T + 30 and T + 45 min; the pool above its start and under its cap | `riverAt[6..11]`, `poolAt[0]`, `poolAt[11]` |
| conservation | `hydroTotal` (ice plus water) within 0.01 m of its first reading at 4T/8, T and T + 45 min | `totalAt[0, 4, 8, 11]` |

A scenario that cannot express this cheaply is a gap fixed at its cause (the
simulation's own fast-forward or rate scaling), never an arc shortened for
the test. The audit holds the run's probes.

### Visual acceptance is per stage and per view

The five stages are reached by state, not by waiting: `water.speed 60` (the
authored lever, prior-art [`water.puck`](../../experimental/debug-world/water.puck)) runs the arc in
three minutes of wall time, and `world.wait until <tick>` lands each stage on
a known tick; `world.exposure pin` holds exposure across the series so stages
compare; `world.lockstep on` before the first tick makes the series repeat
across Worlds. The arc itself takes four minutes of wall time at speed 60
with lockstep off (under lockstep the windowed World steps one tick a
rendered frame, about three a second); a settled still costs about 35 s, so
the tour's size is its still count: the seven views at stages 1, 4 and 5 and
the rim, falls and river at stages 2 and 3, 27 stills in about 20 min a
backend, Vulkan at stages 1 and 5 only. The stages and the tick each lands on
at speed 60 (T = 5 400 ticks after the speed is set):

| Stage | Tick after `water.speed 60` | State reading that names it |
|---|---|---|
| 1 full glacier | +30 | `glacier` ≥ 0.99, `fallsFlow` > 0 |
| 2 mid-melt, falls running | +1 350 (T/4) | `glacier` 0.42 ± 0.02, `fallsFlow` > 0 |
| 3 aquifer filling, river rising | the tick at which `aquiferFill` first passes 0.5 (from the arc's probes, between T/8 and T/4) | 0.4 < `aquiferFill` < 0.6 |
| 4 falls dry, lake at its sill | +5 460 | `glacier` = 0, `fallsFlow` < 0.01, `lakeLevel` within 0.01 of 0.4 |
| 5 homeostasis | +6 750 | `riverDepth` within 0.005 of `riverAt[11]`, `aquiferFill` ≥ 0.99 |

The views, each an operator camera pose (`view.override camera look …`,
the audit's table), and what each must show at each stage,
read against the art pack's panels:

| View | Panel | Stage 1 | Stages 2–3 | Stage 4 | Stage 5 |
|---|---|---|---|---|---|
| Rim and lake | 2 | a grounded ice mass on bare moraine, the lake flat and reflecting the warm rock, clear stones at the near bank and teal depth in the middle, the outlet sill the one place it moves | the ice visibly smaller within the same cradle; the lake at its sill | bare cradle, the lake retained at its sill, nothing over the sill | as stage 4, still |
| Falls from below | 3 | one continuous sheet, transparent turquoise core, selective white edges, spray at the impact, a shadow on the wall | the sheet narrower, foam thinner | a dry face with a residual dark wet streak, no sheet, no spray | as stage 4 |
| Plunge basin | 3 | a dark plunge pocket, expanding foam rings, streaks downstream, wet rock hugging the fall line | the pocket calmer | still water in the basin, no rings | as stage 4 |
| River along its length | 4 | a channel with banks and a bed the current reads over, riffles upstream, foam at bank contacts, the bridge's arch clear above it | the river lower while the aquifer takes it | the river rising within its banks | settled, the bridge's clearance and the pool's quiet margin kept |
| Pool from the path's end | 4 | deep swimming water, clear shallow margins with stones, reflected cliffs and sky, bank contacts | as stage 1 at the river's level | higher | at its settled level |
| Pavilion pane to the reservoir | 5 | air over a low water line; the float on its post touching the surface beside the ticks; the inlet descending | the water line rising with the float | full chamber, the inlet's flow diminished | full, still |
| The aquifer's passage | 5 | the submerged passage from the pool's east wall to the chamber, lit, water on both sides | | | |

Each cell is checked by a settled capture of that view at that stage, on
Direct3D 12 for every stage and on Vulkan for stages 1 and 5, the pair
compared by changed-pixel count and inspected; a capture that fails a cell's
reading fails the stage.

### Motion is checked in presented bursts

A settled capture is still by construction. What moves (the flow layer on the
stream, falls and lake; the spray; the particles once W3 lands) is checked by
`puck_capture_frame` with `mode: "presented"` and `frames: 8` at the
falls-from-below and river views: changed pixels and luma change per frame
over the water well above the lawn baseline (the W1 record: 25–28 % of
pixels by 66–108 levels over the stream against 10–13 % at 1 level), and a
settled still of the same tick unchanged across two Worlds under lockstep.

### Performance is a budget of counts

The frame bar (60 FPS on the RTX 2060 and 4070, 45 on the Deck, highest
quality) is the floor; the lead reads `host.frames` at the five views in the
integration sweep. What a lane measures itself is counts, read with
`world.counters gpu pass sdf.world$glass`, `pass sdf.world$glass-shade`,
`pass sdf.world$mesh`, `summary` and `world.residency`, at the pool, the
falls and the lake views with bakes settled, and compared before and after:

| Count | Budget at each water view | Today (W1 record at the pool, 1280 × 900) |
|---|---|---|
| Glass raster draws | ≤ 8 (every water body, the pane, the falls) | 4 |
| Glass raster texels | ≤ 2 × the image (one layer of overdraw) | 1 346 168 |
| Glass-shade texels | the image (once per pixel, by construction) | 1 152 000 |
| Mesh-pass vertices from water groups | ≤ 150 000 across the pool, the river channel, the basins and the lake | 92 736 (glass vertices) |
| Spray at the falls: the cloud volume's steps × footprint, plus the particle pool's step and its shaded sprite texels once W3 exists | Together ≤ the cloud volume's share before the pool. `impactSpray` stays a cloud volume and `impactSplash` is the pool's, so the pool's work is taken from the cloud's steps, never added on top | the audit's reading |
| Mesh region bytes owed to water prototypes | ≤ today's, read from `world.residency` after a cold bake | the audit's reading |
| Lattice work | one `hydro` lattice step per tick (`physics` counters), the water views stepping every 8 ticks | as authored |

A lane that raises a count past its budget names the dividend the owner's
ruling asks for or reduces it.

### Integration acceptance

The full-arc capture series (five stages × the seven views on Direct3D 12,
stages 1 and 5 on Vulkan) run from one script on the merged head, reviewed
view by view against the art pack's panels and the table above, with the
arc's claims read from its scenario, the counts within budget and the frame
bar read by [the one recipe](streaming-and-memory.md#how-the-bars-are-read).
The series is a tour in the old debug world's `experimental/debug-world/sweep.json` (prior art), so `puck sweep --tour`
repeats it; its captures and contact sheet are evidence in the closing change's
commit, never committed files.

## The lanes

Each lane names its outcome, the invariant it rests on and what enforces it,
the mechanisms it reuses and may not duplicate, and the check that shows it
worked. World authoring is first-class work: the carved channel, the basin
with depth, the falls' geometry and shadow, the visible reservoir, the pool
floor's stones and the readable aquifer are lanes, not follow-ups. Two glass
layers a pixel have landed (option 3 as built); the
reservoir's pane reads them.

The owner's rulings on the three taste calls: the lake rests at its outlet
sill and the falls run dry within 15 simulated minutes after T; the aquifer is
confined, fills by 3T/4 and then backs the river up to a held level; and the
river runs in a carved channel, not a slab over the turf. The chain builds the
first two (the arc); the river's channel
is the third.

### A2. The lake and the glacier

**Outcome.** The lake as a body filling its bowl from the floor to `lakeLevel` (a field surface over the bowl or a solid whose top slides), through which the bowl's floor and bank stones read; the outlet sill the one moving edge. The glacier as a tongue in its cradle with crevasses and melt channels authored as shapes, shrinking about the cradle to bare moraine at T.

**Invariant.** The level is the gauge's, as the river's is; the ice's size is `glacier`'s.

**Reuse.** `lakeSurface`, `glacierMass`, `valleyBasins`, `waterViews`, `lakeFlowLayer`, `glacierPalette`, `meltPalette`.

**Check.** The rim view at stages 1, 2 and 4; `creation stats` for the glacier's bake groups; counts.

**As built.** The glacier is one tongue of ice (`glacierMass`, in `experimental/debug-world/glacier-site.puck`) filling a U-shaped trough that runs down a ridge behind the lake to its back shore at the ridge's own mean slope (the ridge `glacierRidge`, the trough and two grooves `valleyCuts`, the moraine banked on both lips `valleyMounds`, all the north-west wall's own rock in a warm palette; the sector's relief stays out of every cut through `terrainCarveMask`, so the ice lies on the floor and against the walls the cut puts there). The ice is one convex tongue, widest in the basin and narrowing down the ramp to three lobes standing in the lake, its crest proud of the moraine's lips: rows of bent slabs across the flow, each an arc concave up-glacier, merged into one body with low blue risers on the tongue and slots between the icefall's rows (a pale lip over deeper blue walls and a cobalt floor); snow lenses on every up-facing plane that thin to nothing before their edges; splaying crevasses in from the margins; a snowfield névé that climbs into the head wall and feathers over its lip, opened by lens crevasses and a bergschrund; grit along both margins and a moraine stripe down the flow; a scalloped toe, wet at the waterline, with a portal at its foot; and a low relief that melts every face into one skin. A melt channel runs down the tongue and falls into the lake, its water and the churn where it and the portal meet the lake a second, smooth creation (`glacierMass` with `meltPalette`) that shrinks with the ice. Nothing in the ice moves but its size. It melts by shrinking with `glacierLength` about its head, so the volume is `glacier`'s and the toe retreats up the trough as the ice thins; what is left bare at T is the scoured trough, its grooves and the moraine. The lake is the body of water the bowl holds (`lakeSurface`): a cylinder whose top slides with `lakeLevel`, intersected with the bowl's own ellipsoid, so the water ends where the bowl's floor rises to the level and no side stands bare. The floor under it is a lining laid in the same ellipsoid (`lakeStones`' `beds`), so the stones lie on the authored bowl whatever the terrain's relief leaves of it; the cobbles gather in clusters and the boulders heap on the bank, and the breeze over it is calm. The lake’s mix of slow drift and faster outlet flow comes from its authored `flow.region`. Lane A3 owns the falls ribbon.

### A3. The falls on the face

**Outcome.** The ribbon hugs the face profile (standoff to the sheet's own thickness), interrupted where the rock steps out; a wet-rock material region along the fall line and the splash zone (an authored material on the wall's shapes, `weathering` or a paint, whose coverage lane follows `fallsFlow`), left as a dark wet streak when dry; the spray bound to the discharge; the core reading turquoise with white edges (the `fallsGlass` and `fallsFlowLayer` values retuned from the audit's capture).

**Invariant.** The sheet's shape, fold and visibility are functions of `fallsFlow` at the presented tick.

**Reuse.** `fallsRibbon`, `fallsProfile`, `fallsFlowLayer`, world lane 4, `impactSpray`; [authored glass shadow density](../rendering/sdf/handbook/frame-rendering.md#glass-after-the-opaque-image) for the shadow.

**Check.** The falls-from-below view at stages 1, 2 and 4; a presented burst over the sheet; `world.debug-view shadow` showing the ribbon's shadow.

### A4. The pool and the plunge basin

**Outcome.** The pool's floor with shallow stones at the margins and a dark deep end, the drain throat at the west opening joined to the reservoir's passage (one authored route, no decorative hole), the plunge pocket rounded and dark under the falls with wet rock, the steps kept. Contact foam at the bank follows from W1; foam rings and streaks come with R3.

**Invariant.** Every basin collides as it is drawn (unions of admitted primitives, `waterBasin`'s rule).

**Reuse.** `waterBasin`, `stonePalette`, the contact ramp, `waterViews`.

**Check.** The pool-from-the-path and plunge views at stages 1 and 5; the swimmer's buoyant depth scenario (`water-tests.puck`) still green; counts.

### A5. The reservoir, readable

**Outcome.** The reservoir visible through the pavilion's pane, which shades two glass interfaces a pixel (option 3 as built): air over the water line, the float on the surface beside its ticks, readable from the terrace; a descending inlet from the pool's drain into the chamber (authored geometry carrying the passage's water view); the passage lit.

**Invariant.** The chamber's water line and the float read one gauge (`aquiferFill`) through one height scale.

**Reuse.** `reservoirPavilion`, `floatGauge`, `waterViews`, the glass pass.

**Check.** The pavilion-pane view at stages 1, 3 and 5; the passage view at stage 5.

### R3. The particle pool (W3)

As [W3](#w3-the-presentation-particle-pool): the splash at the plunge pocket and droplets at the falls' foot first. Checks there.

### R4. Enhancements

[W2's field source](#w2s-field-source) and [W4b](#w4b-a-bounded-screen-space-march-on-glass), each gated by its capture.

### P1. The tour and the budget

**Outcome.** The full-arc capture series as rows of the old debug world's `experimental/debug-world/sweep.json` (prior art): `water.speed 60`, the five stages at their ticks, the seven views, exposure pinned, lockstep on; the counts of the budget table read at the pool, the falls and the lake; `host.frames` read by the lead's quiet window.

**Check.** `puck sweep --tour` reports every water stop; the contact sheet reviewed against the art pack.

### D1. A stage checkpoint

Deferred to [open items](open-items.md#water) with its mechanism named: a verb that saves and restores a live arena with its lattices and bodies (what `replay.record` snapshots at its arm, `WorldPersistence`), so a stage is a file. The tour reaches its stages by `water.speed 60` (four minutes of simulation a backend, the stills the larger cost), which is within the sweep's budget; the verb is built when a second long-arc feature wants it.

### Order

**Engine gaps first.** Eight of the engine gaps in the
rendering plan's list stop
the water reaching its look, and each is filled before the look work that
would tune around it (the owner's ruling,
[AGENTS.md](../../AGENTS.md#pucks-purpose)). The remaining gaps below determine which authoring lanes can proceed.

| Gap | In this plan's terms | Owner |
|---|---|---|
| 5. Water's colour and opacity do not follow depth over the bed | The glass medium is a function of the path length along the view ray (`sdfGlassThicknessAt`), with one scatter colour and one coefficient per material, and nothing gives shading the water's depth over its bed. The lake, pool, river and plunge read as one flat colour, with no clear shallows and the stones invisible | This plan, as a mechanism under the water |
| 15. The falls have no spray or splash | The gap list's L4: the particle pool ([W3](#w3-the-presentation-particle-pool)) is not built | This plan, lane R3 |
| 8. A moving cutter does not re-carve a baked group | The glacier cannot retreat by a cut and melts by sinking, so lane A2's glacier waits on it | [Gap 8, above](#gap-8-a-cutter-that-moves-against-the-surface-it-cuts) |
| 1 and 4. Terrain bakes coarser than it declares, and relief cannot be masked | The glacier's trough and moraines stair-step and relief buries the lake's bowl, so lane A2's lake and glacier wait on them | [The terrain pass](terrain-pass.md#open-order-of-work) |

The rendering plan’s first wave implements outlet flow, transport from a submerged view and simulation-only lattice rows. Gap 5 still calls for a comparison of the same sloping bed from overhead and from a low angle. Record the opaque geometry, the ray’s path through water and the material’s response at each angle. The existing haze grows with path length, so the comparison must isolate why stones disappear before adding a depth input. Gap 15 follows `water`, which changes
the pass the particles draw through. Lane A2
is built and awaits its look critic; its remaining misses are gaps 1, 4 and
8, so no further sculpting of the lake or glacier runs until they land. The
rest of the order follows. The simulation is the feature's truth and every look binds to
it. A3 to A5 then run in parallel (A5's pane acceptance waits on the two-glass-layers lane). R3 next, since it adds a pass. P1 lands with the last authoring lane. R4 and D1 after the integration acceptance.

---

[Plans](README.md) · [Terrain pass](terrain-pass.md) · [Open items](open-items.md#water)
