# Rendering: decisions

The choices behind [the rendering programme](../plans/rendering.md), each with
the problem it answers and what follows from it. The implemented contract is
owned by [the shader guide](../reference/shaders.md#shader-pipelines-and-live-development)
and [multi-pass shader pipelines](../reference/shaders.md#multi-pass-shader-pipelines):
the vocabulary and its reserved terms, the JSON-authoritative model, the
compiler's ordering, liveness, and cycle diagnostics, the planner, allocation,
submission, and retirement contracts, the ownership seam between the shader
subsystem, the backends, and World, and the pause, reset, and reload semantics.
Their observable guarantees are preserved, not every current API shape.

## The frame does not interpret SDF programs

The frame does not evaluate SDF bytecode per pixel: every view rasterizes the
meshes the residency bakes the program into, and the interpreter's frame
passes, kernels and levers are deleted. The interpreter has a ceiling no tuning
reaches: even with the interpreter compiled away entirely (the upper bound of
per-world specialization) the primary and shadow passes stay several times over
the RTX 2060's frame, and cutting march steps cuts their time far less than in
proportion, because the remaining cost is the fixed price of each program walk.

Worlds are mostly static and sculpted in the editor, so evaluation belongs at
edit time, as in the shipped SDF engines that hold 60 FPS on weaker hardware.
SDF programs remain the authored representation, and the interpreter remains the
evaluator for baking, CPU queries and the editor. The frame reads what a bake
produced: baked meshes, rasterized with shadow maps. Two bake targets were
built and compared on the debug world. The baked-mesh path draws it well inside
the frame budget with the geometry intact. A sparse distance volume marched by
texture reads costs about the same, but loses the scene's materials and breaks
the avatar's composite. The frame-rate bar is read on a quiet machine
([below](#limits-price-the-mesh-pipeline-not-the-interpreter)). Interpreter
tuning stops; the specialization plan is withdrawn.
The field's partial silhouette coverage and per-pixel material blending at
smooth seams do not survive the bake: a rasterized pixel is covered or not, and
the bake point-samples a quad's winning material. Curvature survives as an
estimate: the surface pass derives mean curvature from the baked vertex normals
(`sdfMeshMeanCurvature`) into the visibility record, where curvature shading,
edge weathering and an authored program's `surface.curvature` read it. It
describes the baked normal field, so a feature finer than the bake's cell
contributes none.

## Limits price the mesh pipeline, not the interpreter

The scene ceilings sized for the per-pixel interpreter are retired. Limits
price what the mesh pipeline costs instead:

- **A rigid creation is one shared geometry asset.** A creation with no
  timeline, drivers, effectors, part dynamics, field-changing lanes, cameras or
  faces bakes once in its own space; each copy costs one root transform and one
  draw, never a stamp registration, program instances or a palette copy.
  Spawning, despawning or restyling such a body never rebuilds the program.
  An articulated creation takes a root transform plus one slot per part that
  moves on its own, not one per shape. Those slots are a seat the creation's
  registration keeps for its life, and each region of the stamp pool (the
  articulated seats, the rigid templates, the guess rows) grows geometrically
  and otherwise stands, so a body coming, going or changing form moves no
  other body's slots and lays nothing out again.
- **No scene ceiling is sized for a worst case.** There is no per-creation
  shape cap, no fixed registration pool and no transform reservation for
  shapes a world does not have; buffers are allocated for what the world holds
  and grow. Timings measured on the interpreter set no ceiling. Detail follows
  projected size (the one-pixel rule), never a body's index, and a body always
  wears its own look, never a substitute because a pool ran out.
- **What a creation's size costs** is bake work and resident bytes, counted
  and reported (`puck creation stats`, the bake counters), not refused by a
  shape count. The guards that remain protect representations: skin member
  indices, 24-bit slot, draw and triangle indices, exact-float ranges, the
  material sentinel and region addresses. A guard is never exceeded silently;
  past it a document is refused by name.
- **Kept as work bounds:** the volume table's 64 entries (a world authors any
  number of bounded media; the table holds none whose lane reads zero and,
  past its entries, the live ones the views see nearest, the rest counted
  dropped and not drawn), the resident
  screen slots (`SdfProgramBuilder.MaxScreenSurfaces`, one `UInt128` mask; a
  world declares any number of screens) with the derived-face band following
  the authored screens, lights,
  sky layers and nested views, 4,096 bodies, and 32,768 solid placement
  colliders per world. `SDF_MAX_INSTANCES` bounds one bake program, not a
  world.
- **Field scope depth rises from 2 to 4.** Scopes are evaluated only by the
  bake and CPU queries.
- **Machine budgets are bytes.** Mesh residency and the geometry cache are
  sized from the machine and evicted by size and age, never cleared
  wholesale and never refused on a miss.
- **Performance is read, not ledgered.** [The frame-rate
  bar](#the-pipeline-foundation) is the worst frame at the highest quality,
  read on a quiet machine with GPU counts beside it.

## A program is composed from segments that keep their seats

A scene's program is one packed stream. Emitting it whole on every change runs
every emitter on the frame thread, so one body changing form costs the frame
what the world costs. A program is therefore linked from retained **segments**
(`SdfProgramSegments`). Each emitter names the
segments it owns and a revision for each; a segment is emitted alone when its
revision moves, kept while it stands and dropped when its owner stops naming
it. The frame thread emits what changed; a worker links the kept segments and
builds the program (`SdfCompositionFrameSource.StartBuild`).

**A segment holds a seat.** Everything a program addresses by number is
positional (instance ordinals, material ids, dynamic slots), and other systems
key by those numbers: the pick map, the mesh rows, the bake's groups, the slot
histories. A segment therefore keeps the range of ordinals and of ids it was
emitted at for as long as its sizes stand, and emits against a builder that
hands out those absolute numbers (`SdfProgramBuilder.BeginSegment`). An
ordinal nothing holds is a vacant instance and an id nothing holds a neutral
material. So a segment coming, going or changing moves no other segment's
numbers. Renumbering at link was rejected: it would keep emission proportional
and leave every consumer keyed by a number paying for the whole program again.

**A slot is a seat of one space.** Every owner of a row in the composition's
dynamic-transform table takes it from one seat space (`SdfSlotSeats`): an
articulated registration (`WorldCreationInstances.SeatPool`), a rigid template,
the guess layer, a screen's placement, a body drawn across a seam, and a rigid
copy's root, which the composition seats itself. An emitter names the space it
takes from (`ISdfSceneEmitter.Seats`), and a composition refuses emitters that
name two. A seat is taken first fit and kept until its owner gives it back, so
no owner's rows are placed after another's capacity: an owner coming, going or
resizing, or the table growing past the space's end, moves no other row, emits
no other segment, holds no capture and leaves every bake plan that reads the
rows it read standing (`SdfMeshPathBake.PosesHeld` compares those rows alone).
A row given back reads parked from the next pack (`SdfSlotSeats.ParkUnheld`), and
each seat carries a tag the cadence ledger and `world.budget` name rows by. Laying
emitters' slots contiguously, one region after another, was rejected: a region
that grows shifts everything laid after it, and a padded or relocating layout only
moves where the shift lands. The one capture the composition still holds back is
a build that changes the rigid templates' instance ranges, which the copies name
(`SdfCompositionFrameSource.LayoutWaiting`).

**A build names what it changed.** The link knows which segments only one of
two programs holds. A segment both hold can still change: its hard shapes lose
their step scales when a segment linked after it starts to read their
magnitude. The build compares the step scales the two built programs computed
(`SdfProgram.ShapeStepScaleAt`, after admission rewrote the instructions) and
names every such segment as well; an estimate from the instructions as emitted
can disagree with the program and is not used. `SdfProgramDelta` carries the
ordinals, ids and slots of all these segments (`SdfProgramChanges`) beside the
words that differ. A reader that holds the
earlier program takes everything outside them as it stands. A reader that
cannot use them falls back to treating the whole program as changed, which is
always correct.

**A segment's words hold a seat too.** The packed stream addresses its tables by
number as well: an instruction's row in the header, data and bound tables, a
directory entry's row, and the absolute vectors that locate rigid leaves, side
tables, part records, paints and shade programs. Laid from the counts, one
segment changing size moved every later table base and every record that named
one, so a body's form switch wrote nearly the whole program on the frame thread.
A segment therefore also holds a seat in four lanes of the stream
(`SdfProgramSegments`): instruction rows, directory rows, field heap vectors and
appearance heap vectors, each sized by a bound the segment states from its own
instructions as emitted (`SdfProgram.SegmentStartsOf`, `HeapVectorBoundOf`,
`SdfAppearance.TailVectorsOf`). A composed program declares each table at the
room the composition provisioned (`SdfProgramPlacement`, `SdfProgram.Layout`)
and packs each segment's records at its seats, translating every number it
writes. No kernel walk changes: the kernels find the tables from the header's
counts, which are now rooms, and every other table from the absolute offsets the
stream carries, and a row no segment holds is never reached, since no instance or
world-list entry names it. The segment directory is walked in the order of the
instance ordinals, so a segment's directory rows are taken in the gap between its
instance neighbours' (`SdfProgramSegments.DirectoryGap`); one whose rows do not
fit there is emitted again at the top, as one that outgrew its ordinals is.
Parts share leaves by geometry within one segment, since a record in one
segment's seat may name only that segment's rows. Rooms grow by a quarter again
past a top, and a grown room lays the stream again.

The delta is then named from the seats (`SdfProgram.TryAddRunsFrom`): a segment
seated where the held program held none is owed whole, a seat the held program
held exactly and the tables every program holds are compared, and a seat no
segment holds is owed nothing, whatever stale words the device still holds
there. A switch writes the arriving form's words and the instance and directory
words around it, and a departure only those. A freed seat may be taken by
another segment in the next build: every frame reads the words its own flush
gave it (`GpuRegion`'s residency contract), so a frame in flight never reads the
new segment's words under the old directory. Reserving headroom per segment,
laying volatile segments last and relocating the stream were rejected: each
moves where the shift lands without removing it.

**What the scene emitter names.** Its screens and static placements are one
segment, each stamp-pool registration one, and the rigid templates one, each
emitted when a revision component it reads moves (`WorldSceneEmitter.EmitSegments`).
An emitter that names nothing is one segment, emitted whenever it is asked.

**A reconcile follows the rows that changed.** What the stamp pool registers
is reconciled before the emission, and the same rule holds there: a body's
change of look, cases, scale, occupant or activity reconciles that body's
forms and rigid copy alone (`WorldCreationInstances.ReconcileBodies`), named
by the client's appearance journal (`IWorldStampSource.AppearanceChanges`) and
the census (`WorldBodyStampCensus.TryRefreshChanged`). The pool keeps its
indexes (body readers, wakes, the state watch, held cells, clips, mesh draws)
by entry, so the next pack visits only that body's registrations. Only a
document delivery reconciles every row and body. What a new form's
registration derives (its rig, followed rig, motion plan and part table) is
derived on a worker before the census stamps the body with it
(`WorldLookCompositions.TryPrepared`); the body draws its old form meanwhile,
as it does while the new form's meshes bake.

**Holes are bounded.** A segment never seen is emitted at the top of the seats.
While holes outweigh what is held, the topmost segment is emitted again into
the lowest hole that fits it, one a pass, and seats that cannot settle start
over before a ceiling.

**The pool keeps no form an author did not ask for.** A released form's segment
is dropped at once, so the program's words return to what they were; a form
kept dormant would stay in the program, and which forms are worth their words
is authored (`WorldRowSelector.Resident`).

**A program larger than its tables waits for room.** The tables grow at run time,
and the memory a growth needs is made on the provisioning thread: the source
asks its reader before a frame first carries a built program
(`ISdfFrameSource.AdmitBuilds`), the residency reserves the room at its next
pack (`SdfWorldTables.TryReserveProgram`), and until it stands the frames go on
carrying the held program with live poses. A refused growth is the reader's
refusal, never a stall.

**The bake follows the change set.** The mesh bake keeps every group the change
set does not reach as it stands, and plans and places only the rest
(`SdfMeshPathBake.Restart`). A placed group takes what the library holds of its
geometry, or for a dynamic group of its form, without a copy. A mesh's triangles
carry material ids, so a mesh held under ids that all moved alike (a form
admitted again at another seat) is drawn at that offset
(`SdfMeshLibrary.TryTakeCarried`). Only a mesh held under ids that moved apart is
renumbered by a copy, and never under the gate the frame takes: the build's
thread makes it ahead of the frame, or a pool worker after it
(`SdfMeshPathBake.TakeFor`). A geometry's key is hashed in two levels, the
instruction stream once and each tier's tail over that digest, so asking which
rung of a group's ladder a store holds reads no instruction
(`SdfMeshGeometryBuilder.FormAt`).

The packed stream itself still shifts: its tables are laid out from their
counts, so a segment that changes size moves the words after it, and the upload
copies what moved. Giving each segment its own addressed words is [open
work](../plans/open-items.md).

## Scene light is converted to display values once, at the end of each view's graph

- **What a value means is correctness, not look.** Shading runs in linear scene
  light: twice the value is twice the light. A display expects values encoded on
  the sRGB curve. Each view whose consumer is a display (a seat's view, a filmed
  camera's, a session camera's) ends its own graph with a display pass
  (`SdfWorldPackage.WithDisplay`) that sharpens the exposed scene light at its own
  size, adds the camera's scatter, puts it through the world's tone curve, fades
  those three toward the unconverted light by the view's screen fidelity, and
  encodes on the extended sRGB curve, so headroom above white survives for an HDR
  display. The view's published image is then a working image, and no consumer
  can read it unconverted. The root's `place` pass only places, and the display
  encode decodes a working image once for an HDR output and writes it as it is for
  an SDR one.
- **Three kinds of image.** Scene light is the composite's exposed linear output
  inside a converting view. A window's light is what a view published for a window
  or a sky layer carries: scene light under the window share of its own exposure
  (`SdfViewSnapshot.Unexposed`, or `GeometryOnly` for a sky layer); such a view
  takes no display stage, and its consumer exposes the rest. A working image is
  encoded for the display. One predicate on each side decides the kind: a view
  converts unless it publishes a window's light (`SdfWorldPasses` `Entry.Converts`),
  and a screen reads its picture by its face (`SdfScreenFace`): an opening shows a
  window's light as it is, and a display decodes its working image to the linear
  light it emits, in the screen shading and in the screen emission's reduction
  alike. No runtime check yet refuses a graph that joins two kinds without the
  conversion; the open item is in [the rendering plan](../plans/rendering.md).
- **Authored colour has two types.** A hex literal spells a display colour
  (`DisplayColor`, CSS semantics); shading reads only a scene colour (`SceneColor`),
  which decoding a display colour makes. Surface colours resolve through
  `WorldBakedColors.Resolve`, environment colours (lights, sky, fog, media) through
  `WorldEnvironmentResolve`, a shading program's colour literal through its
  lowering, and an identity's body colour where it becomes a material; each
  decodes there. A letterbox, a matte fill, a pane, a HUD colour and a `source.color`
  stay display colours.
- **The encode is the engine's and the curve is the author's.** The encode has no
  parameter. The tone curve (`render.tone`, Uchimura's toe, linear section and
  shoulder) is authored data whose neutral default is no curve; the standard
  package names one (`worlds/standard/tones.puck`).

## Bloom is a camera's scatter, applied once before tonemapping

- **Where it runs.** Bloom is an optional generic camera effect on each optical
  endpoint (a seat's or a direct camera's output), after the view's HDR
  composite and exposure and before tonemapping. Glass, resolve, sky, air and
  volumes keep their order. Its final read fuses into the view's own display
  pass ([below](#scene-light-is-converted-to-display-values-once-at-the-end-of-each-views-graph))
  after the direct image is sharpened, so sharpening never acts on scattered
  light, and every optical endpoint, a filmed camera included, blooms by that
  one path. Intermediate transport images never bloom: portals,
  windows, mirror continuations, sky layers and raw machine or video textures.
  A camera used both as transport and as a direct output blooms only where it
  is shown directly. Panes, letterboxes and the overlay never bloom, and an
  engaged screen's scatter fades by its fidelity, so a fully framed screen
  shows its exact pixels.
- **How it filters.** A linear, normalized pyramid with no threshold and no
    luminance reweighting by default: a 13-position downfilter, a 3×3 tent upfilter,
  FP32 arithmetic and RGBA16F storage, six half-resolution levels at the high
  tier. Being linear, it commutes with exposure adaptation and needs no history
  of its own. Its radius is a fraction of the output's shorter side, so dynamic
  resolution never resizes its look. The combine is `(1 - s) L + s B(L)`; an
  explicitly authored soft cutoff is the one nonlinear option, and its exposure
  dependence is documented where it is authored.
    Cell-edge reflection and integrated destination-cell resampling preserve both
    constants and total HDR energy, including odd-sized levels and final placement.
    Adjacent contributions share linear samples; odd ratios can require extra
    samples per filter position. Fractional tent widths interpolate whole symmetric
    integer-width kernels, preserving energy while radius varies continuously.
- **Who owns it.** The engine default is off. A world authors `render.bloom`;
  a camera may override it; the quality tier gates its cost; each player has a
  scale from 0 to 1, where 0 is the accessibility off switch. Every diagnostic
  view bypasses it, collider and contact evidence included, and a bloom-only
  diagnostic view shows the scatter alone.
- **A screen material's one-pixel brightness knee is not bloom** and is deleted;
  the material's other treatment terms stay.
- **Its bar** is at most 0.3 ms of GPU on the RTX 4070 at 1280×900 high, with
  both backends matching, read from `world.gpu-timing` and `world.counters gpu`,
  and judged for flicker in presented bursts, never only in settled stills.

## A light is shadowed wherever it lights, and cel shading is a style per material

The illumination research round settled both; the owner ruled the second (a
style per material, not one look per world).

**Cel is the debug world's treatment (the owner's ruling, lifting the
earlier park).** The visual bar requires every place to carry a stylized
treatment, and the standard package's cel style is how the debug world meets
it: every place opts in through its materials, and the direction reviews judge
each place under it. Cel stays a style per material, never an engine default:
the engine keeps the mechanism, and the standard package chooses the values. A
cel pixel passes one tone curve (the display pass's `render.tone`), never one
inside the material as well. The cel work left (the band under indirect
light, ink against the meadow and the portals, a dawn leg) is in
[illumination](../plans/illumination.md#cel-shading).

**Ink is edge signals the engine computes and an ink phase authors write (the
owner's ruling).** Outlines are meant to be performant and expressive. The
engine computes a view's edge signals once (depth discontinuity, normal crease,
object and material boundaries, and the distance to the nearest edge) and keeps
them correct in motion, across dynamic resolution and temporal reprojection.
What an edge looks like (which edges ink, width, taper, colour, breakup) is an
authored ink phase of the shade program in the standard package, run only where
an edge is near. No look's vocabulary names the mechanism: the cel and toon
names in engine schemas, kernels, levers and verbs are a leak, removed by the
[ink plan](../plans/ink.md). The search and the phase are built
([handbook](../rendering/sdf/handbook/lighting-and-shading.md#ink)); the
engine draws no line of its own.

- **Shadow where the response is.** The surface pass queries a light's cascades
  wherever that light's diffuse response is non-zero, a wrapped material's side
  past the terminator included, and filters what it queried. A side it skips
  decodes as fully visible, so any response there is light through walls. Past
  the terminator the receiver's own body stands between it and the light, and
  that body, and only it, lets the wrap's light through. Each cascade holds two
  layers: its depth, the first face the light meets (where it enters the first
  solid it crosses), and an exit layer, the first face turned from the light
  (where it leaves that solid). A triangle facing the light compares against
  the depth; one turned from it compares against the exit layer, where its own
  face is the nearest exit unless another solid stands in front of its body.
  This is exact for a millimetre wing and a metre-thick plate alike and needs
  no thickness estimate. One from the surface's curvature fails flat geometry
  both ways (it lets a separate slab a few centimetres off a flat wing through,
  and shadows a thick flat plate by itself), and a per-vertex thickness cannot
  follow the light's angle. Reading
  the exit layer for every receiver (second-depth shadow mapping, Wang and
  Molnar 1994) would leak light along every lit floor beside a wall's foot,
  where the wall's far face meets the floor, so a receiver facing the light
  keeps the depth. Winding marks an exit only on geometry that encloses a
  solid: baked meshes, and authored meshes whose triangles close a volume,
  which are wound outward like the bake's. Everything else an author can make
  (an open or two-sided authored mesh, a body clipped at a portal's glass, a
  mirrored draw) enters the exit layer whole as a thin caster, so it still
  shadows a wrapped side behind it, and only its own wrapped side loses its
  transmission. A depth peel (the second-nearest surface) would need a
  closed-receiver flag anyway and a fragment-discard pass, and the field's own
  interior distance does not exist for authored meshes. The exit layer costs a
  second raster of each cascade's draws and one more depth image per cascade.
  The exit layer's reading of winding as facing rests on closure, consistent
  orientation, a rigid transform and no clip, none of which the raster path
  guarantees for an authored, clipped, mirrored or deformed mesh; and two depth
  layers cannot say which body a surface belongs to. The
  [transmission plan](../plans/transmission.md) therefore replaces the exit
  layer with a body identity per cascade texel beside the depth, a peel keyed
  by that identity, and the rule that any other body in front of a wrapped
  receiver shadows it while its own body shadows it only by a second chord;
  this entry is rewritten when it lands.
- **The band shapes the light, not the shadow.** A cel style bands a light's
  cosine and keeps its visibility as a separate factor,
  `band(cosine) × visibility`, so the filtered penumbra keeps its softness and
  colour. `band(cosine × visibility)` stays as an authored shape for the harder
  look. Rim lights, the environment reflection and ambient occlusion stay in the
  cel response as in the continuous one; a style never discards a term.
- **A style is material data, and its banding is a program.** Under
  [authored shading](#authored-shading) the banding is the standard's `cel`
  shade program, the one implementation: no kernel bands. Its ink is the
  program's ink phase, over the edges the view searches. The engine keeps one
  mark per material, whether it is styled: a palette row's `styled` opts its
  material in (or out, with `enabled: false`) and every other material
  inherits the world's default `render.styled`, whose program is `render.shade`.
  The standard's `celMaterial` writes the mark, the band and the ink. One scene mixes cel-styled
  and continuous creations. The concrete styles are data in the standard
  package (`worlds/standard/styles.puck`), never an engine default.
- **One lever suppresses every style.** `world.styled off` shades every styled
  material continuously and uninked, a material's own style included, so one
  view compares continuous against cel; a styled material's program keeps its
  surface phase and loses its light and compose phases, rather than any row
  being rewritten.
- **A style can follow state.** A palette row's `styleSelect` binds its look, a
  style mark and a program per case, to a state cell, so a command that writes
  the cell swaps the look with no rebake and no compile (every case's program
  is declared). The humanoid supports both cel and plain looks this way, swappable
  live for playtesting as binding layouts are (the owner's ruling): `avatar.style
  Cel|Plain` writes the `avatarStyle` cell its palette rows read.
- **A program that omits the surface phase keeps the material's layers.**
  `cel` only lights and composes, so a banded material keeps its weathering,
  inset and flow until the layers themselves migrate
  ([the author-shaders plan](../plans/author-shaders.md)); a
  program with a surface phase replaces them. Programs run by default
  (`world.shade programs`), since the cel treatment is one.


## Authored shading

Authors bring their own shading as **authored shading programs**, never as
shader source (the owner's ruling puts author shaders in scope: AGENTS.md,
"Authors rule"). An author writes a `shade` program on a palette slot in
`.puck` against a fixed surface interface. `SdfShadeProgram.Compile` lowers it
to one canonical op stream, which the shading kernels interpret at once and
the engine specializes in the background into a kernel of its own, a derived
product identified from its inputs.
`SdfShadeProgram` is the implemented admission and `SdfShadeHlsl` the shader side
of the contract ([the shading switches](../rendering/sdf/handbook/lighting-and-shading.md#shading-switches));
[the plan](../plans/author-shaders.md) holds the remaining steps.

**A program, not source.** Every surveyed engine takes shader source somewhere
(Unreal's custom node, Unity's custom function node, Godot's shading language,
Bevy's per-material WGSL); a few lower a program of their own (Destiny's TFX
expressions, MaterialX) or expose parameters alone (Dreams). Puck takes the
program, for reasons that are its own rulings:

- *Cost is attributed before the GPU sees it.* A program the engine lowers has
  a static cost the compiler counts and `world.budget` prints. Raw source has
  none, and the spelling-equivalence guarantee cannot extend over text an
  external compiler sees.
- *Termination and memory safety come from the language, not the driver.* No
  runtime protects the frame: an operating system resets a hung adapter after
  seconds, and the bar is 16.7 ms. So the bound is static. Every loop unrolls
  at compile time, every call inlines, every operand is relative to the
  program's own slice, and a program whose worst case exceeds
  `SdfShadeProgram.MaxWork` is refused by name.
- *One lowering owns both backends' gaps*, which raw source would hand to
  every author.
- *No simulation state, by construction.* A program reads only the stamp
  (`SdfShadeOps.Inputs`). There is no spelling for a buffer, a descriptor, a
  neighbour pixel, a world cell or another world, so a program is a
  presentation-only float path outside the determinism contract.

What a program cannot do follows from those bounds: bring a resource, add a
pass, loop a count the compiler cannot see, or read another pixel. Expression
grows by adding ops to the one table (`SdfShadeOps.Table`), each with a
declared cost, never by opening the bounds.

**A surface function the engine lights, in three phases.** A program has a
`surface` phase before the light walk (the material's final response and
shading normal), a `light` phase once per light the walk visits and a
`compose` phase after the fold. The walk leaves out lights that cannot reach
the view or the 8×8 tile (past a light's range or outside a spot's cone), and
traced lights the surface's probes do not see, so a light phase cannot rely on
running where its light's `reach` is zero or where a traced light's
`probeShare` is zero
([the rule](#a-pixel-walks-the-lights-that-reach-it-and-that-its-probes-see)).
A phase it omits takes the standard's default. The engine keeps what
a per-pixel program cannot express: the shadow filter, the irradiance gather,
the edge search (it reads neighbouring depth, normal, object and material, and
hands a program the distances), local adaptation and the atmosphere. One generated invocation serves opaque and glass shading. The
surface pass, the bake, the cascades and the irradiance trace never run a
program.

**The probes and the meter see the base response.** A palette slot's base
`color`, `metal`, `emissive` and `bleed` are the lighting-representative values
the irradiance relight and the exposure meter read; a colour or an emission a
program computes does not bounce and does not meter. The standard's templates
derive their look from those base values, and `world.budget` names a program
whose emission is computed.

**Parameters are data, and structure is identity.** A template's parameters
are runtime slots in the material's rows unless the lowering finds one in a
structural position (a loop range, a shape's type), where it must be a
compile-time constant marked `structural`. A program's identity is its
canonical stream, its parameter layout and the op table's fingerprint, never
its parameter values, so two materials that differ by a seed or a colour share
one program, one kernel and one bin, and sweeping a colour compiles nothing.
Every spelling that lowers to the same stream costs the same.

**A world holds each program once, and a use names it by content.** A style
used on a hundred creations is one program and a hundred references, in the
compilation, the world definition, its projection and the renderer alike
(AGENTS.md, "Ergonomic is optimal"). Copied into every palette row, the
standard's `cel` alone would be thousands of expression nodes a row, and the
gallery's plinths and labels together would pass one compilation's work limit.
Two shapes were weighed: a deduplicating compact form of each inline
copy, and a table the uses name. A compact form still repeats the program in
every creation document and in every reader's memory, so the table was taken:
the world's `shades` table holds each program under its identity, the
SHA-256 of its canonical definition, and a palette row, a look case and
`render.shade` each write that key. The identity is computed from the program,
never authored or recorded, so equal programs from any document are one row,
composition adopts rows whole, and a creation's canonical hash, which covers
its keys, covers what it shades with. The table a definition writes is derived
from its uses, so it never holds a program nothing names. Every door that turns
bytes into a live world resolves the keys against the table, and a key the
table does not hold, or a row whose key is not its program's identity, is
refused there. Nothing changes for the renderer: it already compiled programs
by content and specialized by identity. The bake never reads a program.

**Specialize each program independently while preserving its appearance.**
A program compiles to its own views, glass, binned views and particle kernels
as needed. `SdfShadeKernels.Plan` generates one program per closure, so an
edit invalidates only that program's outputs. The compiler cache and compile
turns serve both `world prepare` and the runtime. A completed program publishes
without waiting for other programs; visible draw programs enter the first
compile wave, followed by other active programs and unused declarations.

The binned kernel may omit work only when every binding of every arm permits
it. `SdfWorldTables.ShadeBindings` intersects the omissions across the base
and per-view tables, including glass rows that host draws can use as opaque.
The empty unit covers unprogrammed rows. A plan that temporarily sends other
rows to plain uses the unrestricted kernel. Paint affects albedo even if no
program reads coverage. Only an authored surface phase replaces the layers.
The view adds final mode and the packed light table's single-word selection
when applicable. The variant enters the generated source of the binned views
kernel alone, so it enters the identity of a unit that holds that kernel and
the pipeline names of no other kernel (`SdfShadeKernels.VariantOf`,
`SdfShadeKernels.IdentityOf`): a change of variant compiles one kernel a
program and joins the rest to the pipelines already built.

**A unit serves for as long as it is correct for the frame.** Every variant
flag is an omission: the kernel compiled without it decides the same thing at
run time from what the frame binds (the view mode, the light table's count
against `SdfViewLights.UntiledLights`, the material rows), as the interpreter
does, and the filter pass decides tiling from the same count whatever unit
shades. So a unit serves while every omission it compiled is still proved
(`SdfShadeKernels.Serves`), and the residency's one door
(`SdfWorldResidency.Keeps`) holds every unit in service to that rule whenever
what the frame proves changes, before any completion is taken. A unit that
serves but is not exactly the frame's request (it compiled fewer omissions, or
lacks a kernel its uses now need) stands in: its program's exact unit builds
behind it and replaces it once whole, the same mechanism that retires the boot
unit. A unit is built once; a larger or other unit always builds behind it.

A frame can also lose a proof, and then the unit that omitted it cannot
serve. For the proof play moves, the light table's size
(`SdfShadeKernels.PlayProofs`), each exact unit that omits it keeps a reserve
without it, built after every other build and parked, so lamps crossing the
threshold shade with a unit already compiled. A threshold with hysteresis
was rejected: it is a look the engine would pick for authors. Final mode is
not reserved, since only an operator's debug view loses it, and the binding
omissions move with a document's content, whose edit compiles anyway. The
parked budget grows with the wanted programs, two units each, so a reserve
and the unit a flip set aside never evict one another. Parked units and boot
hints match the variant.

The interpreter therefore runs only for a program that has no unit that
serves the frame. `world.counters sdf.residency.shade` reads it: frames and
programs interpreted, the part whose program had a unit before, successors,
reserves and dropped units, and one `moved` kind per variant flag;
`world.shaders.tier` counts the programs standing.

`world prepare` knows the declared programs before a host binds materials.
It exports the general kernels and both final binned walks for each program
and for plain pixels. A player without DXC selects from those variants.
With DXC, the live binding tables can also rule out material work.

Pending programs run through the fixed interpreter. Published permutations
hold no interpreter arm: readiness in the material tables partitions pixels
between the interpreter and the program owning their identity. This preserves
authored shading during an edit without keeping interpreter state in every
specialized kernel. A glass stack whose interfaces name different programs
remains interpreted; a stack sharing one program uses its permutation.
Publication re-renders shading once while retaining geometry and history, so
the tier diagnostic makes the transition visible even in a still scene.

Compiling all programs into one switch was rejected because its optimizer and
driver work grew together and any program edit invalidated the whole set. A
cold boot still compiles the programs it first wants as one boot unit, so its
first frames shade specialized after one compile a kernel, but that unit only
stands in: its arms share one light walk, so the compiler keeps every arm's
values live across it and the unit runs at a lower occupancy than any arm alone
(on RADV the waystation's seven programs took 256 registers together and 168
each). Each of its programs then builds its own unit behind every other build,
and they replace the boot unit together once all are whole, so no program is
shaded by two units at once; a unit whose variant or kernels moved stands in
the same way.
Drawing pending programs as plain materials was rejected because it removed
their authored appearance while compiling. Both execution tiers still derive
from the same typed op functions with precise results and sanitized outputs;
the lead judges their visual agreement on both backends. Offline compiler
reports identify DXC passes, while separate runtime bytecode and pipeline
completion reports distinguish compiler work from driver construction.

**Pixels shade in bins by whole tiles.** A frame that runs programs classifies
8×8 tiles after the tile-coherent filter and shades the tiles with no program
on a plain kernel, so a pixel that runs no program does not pay a program
kernel's registers. The filtered occlusion and shadows go to a record of their
own, because a group writing them into the visibility record would race a
neighbouring group's gather, and the filter pass writes each tile's light masks
beside its bin, so a binned views kernel reads everything it shades a pixel by
from records and holds no group state. A tile is still the unit a job shades:
a list of shading samples in a tile's place is the
[frame budget](../plans/frame-budget.md)'s next
step for this pass.

**Pipeline state stays engine-owned.** A program changes compute bytecode and
nothing else: no authored blend, depth, format, binding or workgroup size. The
pipelines a world's shading needs are therefore its declared program sets,
listed by `world.budget` and compiled by `world prepare`, and nothing an author
writes makes a driver specialize a pipeline the engine did not enumerate.

**The invariant.** Every instruction the GPU executes on an authored program's
behalf is either the interpreter kernel, whose per-pixel work is bounded by the
program's static cost and which reads only the program's own slice, or a
kernel the engine emitted from the same canonical stream through the same op
table; every group that may run a program is admitted within
`SdfShadeProgram.MaxWork` of predicted work, and every shading dispatch of such
groups is a job of at most `SdfShadeDispatch.MaxJobWork`, a bound on what one
dispatch holds between preemption points, never a frame-time control, so a view
of ordinary programs shades each bin in one dispatch a kernel; and no shadow slot a program's
response can reach is left unqueried. Five doors enforce it, and no caller has
a way around one:

1. *The compiler is the only writer of program words.* `SdfShadeProgram` has a
   private constructor and `Compile` is its only admission door; a program
   reaches the appearance words only through `SdfAppearance.Pack`.
2. *One op table, one generator, one semantics* (`SdfShadeOps.Table`,
   `SdfShadeHlsl`). `puck shaders generate --check` fails on drift, and the
   table's fingerprint joins the kernel stamp and every specialization's
   identity, so a kernel built against another table is refused.
3. *One slice reader.* Both tiers and the shape helpers read program words
   through the reader that takes the slice from the material row.
4. *One planner.* `SdfShadeDispatch` turns every shading extent or bin into
   bounded jobs and records their program identities; its `Record` and
   `RecordBin` are the only shading dispatch calls.
5. *One surface-pass decision.* The surface pass queries shadow slots by the
   material's packed demand (`sdfMaterialShadowDemand`), which only the
   lowering writes from the program's proven wrap and tilt bounds, and an
   authored light phase reads zero visibility on a slot that was not queried.

Where the guarantee stops: the static cost bounds work, not time, so the bound
is a measured margin and not a proof against a driver timeout, and a submission
of many jobs is not bounded. The interpreter's register allocation is bounded
by the op table, not by any one program. The emitted kernel's correctness
rests on the shader compiler and the driver, as every kernel's does.

**The owner's rulings.**

- The **light hook** ships: an author may change how a material responds to
  each light. The standard package keeps consistent lighting by default; a
  world that replaces it does so as its author's choice.
- **Image data** a program samples comes after specialization, so a texture's
  cost is charged in `world.budget` like every other op.
- The **screen effect hook** (a program over the composite's output) is
  deferred.

## Presentation demand follows the paths to a display

The composed graph owns the screen footprint of a view. A seat supplies its
viewport. A filmed camera takes the largest footprint by which a reader can
show it, including paths through other cameras. Keeping a camera registered
preserves its identity and its place in the frame. Registration alone gives
its detail planner no audience. The gallery demonstrated the difference when
its atrium scheduled no secondary render yet staged camera demand for meshes
on every frame.

A portal keeps its entrance registered across camera cuts. Its destination
needs screen mappings and source instances only while that image or an
independently exported camera has a reader. `WorldNestedScreens` keeps probe
cameras discoverable while the destination is dormant. A displayed image at
the nesting limit still shows its authored fallback.

We considered asking every scheduler to walk the portal graph, reading the
depth buffer synchronously, and carrying the graph's answer in the frame.
We chose the frame. `WorldViewGraphHost` already composes screen coverage and
authored nested quality across readers. `SdfPortalSight` consumes completed
`SdfMeshOcclusion` depth results and checks the slab, camera and movement
margin before accepting a hidden verdict. Unknown coverage stays eligible.
The frame carries display height separately from render resolution. An
undisplayed view requests no detail. A displayed view asks for detail up to
the smaller of its output height and the height at which it is seen.
`SdfMeshDemand` combines readers in world space and the residency selector
owns their shared storage. The quality table sets the minimum refresh rate at
each display share through `WorldNestedViewQuality.RefreshHertz`. A zero rate
holds a seeded image. An absent rate requests every frame. A camera cut drops
the previous display shares so a newly visible reader can request its image.

For a light, caster, probe or pose the reader can be indirect. A caster can
shade a receiver on screen, another rig can read a pose, and a visible
surface can receive light bounced outside the frustum. These dependencies
must enter the demand decision before their producer can sleep. A sampled
draw mark alone cannot prove that all readers have released a mesh.
Authoritative rules and physics advance independently of presentation.

A probe supplies light and shadow visibility to the same interpolation gather.
The gather at a bounced ray's hit can read it even when the probe lies behind
the camera. Live probe selection therefore keeps a cell when a displayed
camera can reach its support, a static triangle's bounding box intersects
that support, or the cell sits at the clamped edge of its window.
`SdfMeshIrradianceScene.MayContainReceiver` queries the trace scene used by
the bounce. The support includes the surface normal offset. This lets the
renderer omit cells in empty space while preserving potential indirect light
paths. An explicit full-volume convergence still fills every cell.

An author can name a placement subtree for local inspection. We considered
masking draw calls and projecting the delivered scene before it declares its
readers. A draw mask leaves the screen binder, lighting and bake planner
working for an absent exhibit. `WorldPresentationFrames` supplies the visible
rows to those consumers together. Spatial children and attached placements
follow their parent. The `presenting` block gives rows emitted by a template
one owner even when they use world coordinates. Face indices and body-look
indices keep their authority assignments as the presentation changes.

## Quality is a tolerance against the reference image

A view has a reference: the picture it converges to when no decision trades
accuracy for work. Every mesh draws its own triangles, the view shades every
pixel of its extent on every frame, and each smooth light term is evaluated
for its own pixel with the most samples its kernel takes. Quality is how far
the picture a player sees may stand from that reference, in the display's own
units: the pixels a surface or a shading edge sits from its place, and the
levels of 255 a pixel reads from its value. A count of samples, taps or texels
says nothing a player can see until the display's size and the view's distance
are known, so no count is a quality, and no quality table names a count a
tolerance decides.

`SdfTolerance` holds the five tolerances a world authors in
`render.tolerance`. Each is the only place its decisions take a number from.

| Member | Unit | What it admits | What reads it |
|---|---|---|---|
| `form` | display pixels | how far a drawn surface may sit from the surface its field describes | the tier a group is baked at (`SdfTolerance.BakeRows`, through `SdfMeshDemand.Observe`), and the level a draw takes and the band that keeps its floor (`SdfTolerance.DetailRows`, through `SdfMeshDetail.Of`) |
| `edges` | display pixels | how far a shading edge may sit from its place | the grid a view shades and reconstructs from (`SdfTolerance.Grid`, through `WorldRenderSettings.RenderScale`) |
| `light` | display pixels | how far a smooth light term may be shared | the cell an ambient-occlusion evaluation, a penumbra's blocker search and a reflection ray serve (`SdfTolerance.LightCell`) |
| `value` | levels of 255 | how far a pixel's light may read from the reference's | the taps a sampled light term reads (`SdfTolerance.Taps`, through `SdfSurfaceQuality`), the least reflection that traces a ray (`SdfTolerance.ReflectionLeast`), and the change at which a pixel's history restarts and its tile stops holding (`SdfTolerance.LightChange`, through `SdfViewsRate.Under`) |
| `lag` | frames | how long a standing pixel's shading may wait | the interval a held tile shades at (`SdfTolerance.HoldFrames`, through `SdfViewsRate.Under`) |

Half a pixel is the bound of a display in place: a point lies at most that far
from the centre of the pixel that holds it, so a place error under it cannot
be shown. One level is its bound in value, the step between two colours it can
emit. `SdfTolerance.Bound` is those bounds with no frame of lag, and it is what
a world that authors no tolerance runs. A level is a share of a pixel's light
that depends on how bright the pixel is and on the curve the display pass puts
it through, so the resolve weighs a change of light on the display itself: it
exposes both samples, applies the world's tone curve and the sRGB encode, and
restarts the window where they differ by more than `value` levels
(`sdfResolveLightChanged`). One share for every pixel would either let a bright
pixel move several levels or restart a dark one for a change no display shows. A bake never demands a cell
under the bound, whatever `form` says, because no view resolves one. The
standard's look authors its own values in `worlds/standard/quality.puck`: the
bound for form, edges and value, a pixel for light, and four frames of lag.

A sampled light term reads the taps its value asks for. An ambient-occlusion
evaluation's rays, a penumbra's blocker search and filter, and a frosted
interface's blur each estimate a mean, and the mean of `n` taps strays from
what it estimates in proportion to one over the root of `n`. Each term has the
count that holds one level, which the reference reads (32 rays, 32 shadow
taps, 16 frost taps), and a view reads that count over the square of its
`value` (`SdfTolerance.Taps`): a quarter of them at two levels. A reflection
is decided by a bound that needs no estimate. A surface that returns a share
`s` of the light arriving from every side cannot move its pixel by more than
`s` of the display's range, so a reflection whose share is under `value` levels
of 256 traces no ray and stays inside the tolerance. A ray that does trace
marches the whole budget (`SdfScreenReflections.Reads`), because one that gives
up early answers with the irradiance volume, and no member bounds that error.
We considered scaling the budget with `value` as the taps scale. A march is no
estimate of a mean, so the law that fits the taps says nothing about how many
rays a shorter budget loses.

The members scale together. A quality table carries `toleranceScale`, the
share of the look's tolerances a device runs, and may replace a member where a
device's balance differs. A device that cannot afford a look therefore keeps
the look's balance at a coarser whole, and one authored look serves every
device and window size, because each member is measured on the display that
shows it. A nested view is measured on the pixels it is seen at
([presentation demand](#presentation-demand-follows-the-paths-to-a-display)),
so a tolerance needs no separate statement for a portal or a screen.

The reference is a lever. `world.tolerance reference` renders every view with
no tolerance, and `puck look --reference` measures a view against it
(`LookError`). The simulation stands, the still and the reference are each
taken twice, and a pixel either pair disagrees on is left out, since it shows
something that moves by itself.

A view meets its tolerance when at most one in a hundred of the pixels judged
lies outside it (`LookError.Bar`), the share of its frames a frame bar's
one-percent low sets aside. A pixel is inside when each of its channels is
within `value` levels of the range the reference's channel spans over the
square its content may have come from, read between pixels as the display's
own filter would. The square reaches `form` and `edges` together along each
axis at an edge, and the larger of that and `light` everywhere else. A pixel is
an edge where the reference's luma ranges sixteen levels or more over the
three by three pixels about it. The picture judged is a frame as the display
shows it, the worst of four: a settled still holds presentation until its views
converge, and a player sees no such frame. The settled still is read too, since
the gap between the two is what the view's frames add of their own. We
considered a percentile of each error taken apart. A light term shared across
a cell moves a gradient by a pixel, which is `light` at work and reads as
several levels of value, so two separate percentiles fail a view for doing
what it was asked to.

Beside the verdict the measure prints where the error lies: at an edge a
difference of `e` levels across a contrast of `c` is the edge sitting `e / c`
of a pixel from its place, and everywhere else the difference is levels of
value. `--against` and `--restore` measure any two configurations the same
way, which is how one decision's share of an error is read. A reading leaves
the view's exposure alone: a pinned exposure adapts nothing locally, which is
another picture than a player's, and a meter that travels during a reading
shows as the two stills disagreeing.

A frame-bar verdict names the tolerance it was taken at beside its device and
size ([the bars](../../AGENTS.md#the-bars)).

We considered one scale with no members. A look that lives on its lines would
then lose them at the rate it loses a penumbra's interior, which the eye
forgives far sooner. We considered a setting for each pass. A pass serves more
than one kind of signal (a shadow has a contact edge and a penumbra), so a
pass's setting spends work on what cannot be seen to sharpen what can. We
considered a budget as the only control, the frame time a device must hold. A
budget decides how much to give up and the tolerances decide what; the
dynamic resolution that moves a view's grid under its ceiling is that control
for one member today.

The members a tolerance does not yet decide, and the measure's limits, are
open work in [the tolerance plan](../plans/tolerance.md).

## Placing a rigid space

A uniform scale multiplies every distance to a surface by the same factor.
Baking a mesh at each scale makes moving a room depend on every exhibit's
triangle count. `WorldRigidAssets` keeps a unit-space template per rigid
creation and draws each occurrence through its composed frame. A camera
bookmark can use the same placement as its subject. The simulation resolves
the frame in fixed point through `WorldPlacementFrameCompilation`. A spatial
volume with `CarriesBodies` carries travellers standing inside it.

An attachment contributes only while its carrier is active. The creation
packer and both paths through `WorldRigidAssets.PackRiding` ask
`WorldAttachedPose.IsRiding`. A missing carrier empties the rigid copy's draw
range. The copy stays subscribed so it can reappear. The body journal covers
pose and activity, the appearance journal covers a placement's occupant,
and the state row versions cover the carrier cell and every document
binding on the attachment. On the authority `WorldPlacementAttachment`
caches the fixed conversion of a literal offset. For a bound offset it
converts the current value when contact or gravity resolves the pose.

`WorldSolidField` groups static solids under the nearest moving frame. Its
distance grid and exact query program stay in local coordinates.
`WorldColliderSet` publishes the posed analytic colliders to navigation.
Light has further dependencies. A window gives an interior receiver a path
to an outdoor light and caster. `SdfMeshIrradianceScene` groups emitting
triangles into patches in mesh space. A placement carries each patch's
centroid and changes its projected area. `SdfMeshIrradiance` places its sampling grid
in world space and `SdfWorldShadows` fits each cascade in light space. Reuse
of illumination requires the receiver, caster and source to keep their
relative transforms.

## A raster pass draws only what it can show

Every raster pass skips the mesh draws it cannot show any of, by a world box per
draw tested on the GPU by the selection kernel (`SdfMeshOcclusion`,
`sdf-mesh-selection.hlsli`, with `SdfMeshBox` and `SdfMeshCull` as the host-side
twin that glass visibility and update rates still use): a view's mesh and glass
passes against the view's frustum before the frame's far distance, a shadow
cascade against its light's box and, swept along the light, against the
receivers the view shows. A skipped draw lies wholly outside what the pass's
rasterizer keeps, or casts only where no visible receiver reads, so the cull
changes no pixel and needs no authoring: every world gets it, and every nested
view culls by its own camera, which for a portal window is the frustum fitted
through its glass. On the debug world it removed 31% to 95% of a frame's
triangles across eight indoor, outdoor and through-portal views
([visibility](../plans/visibility.md)). The test
is conservative where exactness would risk a pixel: a pixel margin past the
temporal jitter, a thousandth of the near distance in front of the near plane,
the shadow filter's reach around receivers, and no box at all for a skinned
draw whose vertices the GPU places. Occlusion, levels of detail and residency
build on the same per-draw box; authored areas are not assumed, because the
debug world's levels are open plan and name no rooms. Hidden geometry is found
by a depth-based occlusion test that needs no authoring, not by authored rooms:
each view's mesh pass draws what its previous frame found visible, builds a
pyramid of the farthest depth it drew, tests every box the box cull keeps
against it on the GPU and draws the newly visible in a second phase of the same
frame, so the test is conservative and a disocclusion is never a frame late.
Each phase keeps staged draw order. Exact coplanar depth ties across the two phases
can resolve according to the preceding visible set, including in a settled still. Glass
never occludes, and each nested view tests
against its own depth. On the debug world it removed a further 34% to 61% of
the mesh pass's triangles where walls and slabs hide exhibits
([visibility](../plans/visibility.md)).
The far cascade also uses current camera-depth receiver coverage and two-phase
light-space entry depth; exit and optical lists remain independent of entry
visibility. `world.cull camera` isolates cascade culling while keeping camera
occlusion, and `world.cull frustum` keeps the box cull alone for comparison.

### A level's error is measured against the field, in world units

The field-levels audit (`SdfMeshFieldLevels`, `puck mesh audit --cpu
--field-levels`) is the instrument that judges any level source. What it
measures for a level, so that the field's scale never enters a recorded error:

- **Mesh to surface.** From each witness (the level's vertices, triangle
  centroids, edge midpoints, and a grid at the level's cell over any larger
  triangle) the oracle walks along the field's gradient in steps no longer
  than the level's budget until the field changes sign, then bisects the
  bracket to `τ`, a sixteenth of the group's finest cell. The bracketed
  distance is an upper bound on the distance to the surface whatever the
  field's slope; a witness that finds no crossing within twice the budget
  refuses the level. `|f| / L` from the program's Lipschitz analysis is printed
  beside it as a certified lower bound; a first-order value-over-gradient
  estimate is used for nothing.
- **Surface to mesh.** Level 0's vertices and a grid over its triangles,
  bracketed onto the surface the same way, measured to the level's nearest
  triangle by exact point-to-triangle distance through the triangle hierarchy
  (`SdfMeshIrradianceScene.TryNearestSurface`). A witness inside the group's
  whole field by more than `τ` lies on an interior surface and is excluded.
- **Enclosure**, for a level contoured at an outward offset: a surface witness
  outside the level's mesh by more than `τ` refuses the level, so two closed
  groups that touch at level 0 touch at every level.
- **Attribute error.** A surface witness's distance to the nearest level
  triangle of its own material is its material error, and a witness whose
  normal differs from the level's by more than the collapse's widest angle is
  normal-mismatched; such witnesses group into connected runs over level 0's
  adjacency, and each run contributes its half-diagonal.
- **Vanished parts and the terminal level.** A component of level 0 with no
  level triangle within the budget contributes its own half-diagonal. The empty
  level records the group's half-diagonal as its error and zero vertices, and
  is selected by the same walk.
- **Skinned groups** are measured per member in the member's slot frame, so the
  rest error holds in every pose for a vertex that rides one member; a blended
  fillet's posed error is bounded by the blend's admitted envelope.
- **Recorded error** is the largest of the two geometric directions, the
  material runs, the normal runs and the vanished components, raised to the
  finer level's. The guarantee stops at the witness spacing, `τ`, and features
  thinner than level 0's sampling; the audit's `MissingCrossings` runs on every
  level as part of acceptance.

Measured on the default character's mech suit, the `hall-stairs` union and the
`shape-trims` face, an outward-offset field contour was rejected as the route
past the collapse's floor: at no more triangles its recorded error exceeded the
collapse's on most groups, carved and thin parts flipped or were refused, and
appended below the collapse it cut the suit's coarsest total by about a third, not the order of
magnitude needed. `SdfMeshCollapse` stays the one level source; the bake pays
for no field level. The normal component binds the contract on nearly every
level measured, so appearance filtering at coarse levels is what would let any
chain go deeper. The collapse itself answers thin parts: a corner may slide
along any of its creases, and the normal bound is waived within the level's
error of a sharp turn (`SdfMeshCollapse.SharpDegrees`), so a plate thinner than
a level's error closes to a card. What reopens a field level source is one that
encloses carved and thin parts at coarse cells and brackets every witness there
([virtual geometry](../plans/virtual-geometry.md)).

## A pass stands on what it can show

A pass's signature folds the changes its own draws can show, not the
residency's. Each raster pass of a view holds a motion scope
(`SdfMotionScope`): the cull the pass draws under and a revision that moves when
a draw that cull keeps changes. The passes that shade what a raster pass drew
sign with its scope.

- **What it replaced.** Every pass folded two residency-wide revisions, one for
  the transform table and one for the draw records. On the debug world a few
  thousand records move every frame (grass, the standing body's breath), all
  presentation-clock motion that a paused simulation does not stop, so no pass of
  any view stood on any frame.
- **Options weighed.** Keep the residency-wide revisions and reduce the motion
  (it is authored, and real); hash each view's visible records (a cost on every
  frame for every view, and it cannot see a draw leaving); or judge each change
  once, when it is staged, against the culls the passes already draw under. The
  third costs nothing when nothing moves, and one box test a scope while
  something does.
- **What keeps it honest.** A scope's cull is the cull the pass's latest
  recording drew under, built by the same function for both
  (`SdfWorldPasses.CullOf`), and a draw is judged by the box in its record, which
  is the box every pass selects it by. A change is judged by the box before it
  and the box after it, so a draw leaving a view moves the scope as a draw
  entering does. A cull other than the one the scope held moves the revision,
  and no revision is ever reused, so a camera that returns to an earlier pose
  never returns to an earlier signature. What no draw's box bounds is named in
  one place (`SdfWorldTables`' motion scopes): a skinned draw takes a host bound
  under the shared rows and every view's pose overlay, written into its record so
  every pass selects it by that bound; a light, a medium and a paint riding a
  slot take the box they reach; a screen's emission takes the half sphere its
  range reaches in front of its face; and a whole-table seed moves every scope.
  A screen's light is eased to exactly zero at its range, sized from its peak
  luminance as a point light's is, so a view past the range shows none of it.
  Emission moves a scope's lighting revision, not its revision, since no pose
  changed.
- **A standing view.** `SdfWorldPasses` keeps the pass signatures of each
  instance's last submission. `PassesStand` asks the same `PassInputs` as
  recording for every part, including conditional passes and the optical
  tail. A missing signature requires recording. `Entry.Fit` selects the
  captured camera once for constants, shadow layers and screen routing.
  The image signature includes each sampled slot's producer or absence
  and a value copy of the fitted sky parameters. The graph must still
  vouch for every sampled publication.
- **Where the guarantee stops.** A kernel that starts reading a transform slot
  for something that list does not name leaves a pass standing on a stale image,
  and nothing but that list catches it. An opening (a portal's window) shows
  luminance no peak bounds, so its emission reaches every scope that shades.
  The skinned bound is checked against the CPU twin of the pose
  (`SdfMeshSkinBoundLawTests`), not against the kernel.
- **At scale.** A zone is a world with its own residency, so a view pays for the
  movers some view of its own zone can show: a body no view or cascade can show
  already holds its pose (`SdfUpdateRates.Bodies`), and each one that moves is
  judged against each scope until the scope's first change of the frame.

Anything that trades a visible change for cost, such as a level of detail, an
unloaded residency ring or a culled small object, switches only beyond the
distance at which the switch is barely perceptible (the owner's ruling). The
switch distance is derived from the change's size on screen at the view's
resolution, not fixed in metres.

The owner's rulings for levels of detail:

- A coarser level of a baked mesh is drawn where its recorded geometric error
  projects to at most one display pixel. A view switches back to the finer
  level only above 1.1 pixels, so a level does not flicker at the boundary. A
  shadow cascade takes the coarsest level whose error is within one of its
  texels.
- The first level is lossless: coplanar lattice quads merged into the polygons
  they tile, changing no pixel.
- The irradiance trace reads that merged mesh, which never changes with the
  camera.
- A static union larger than one chunk (the hall) is split into chunks only once
  the merge's savings are measured.
- On-screen sizes for levels of detail and update rates are measured in display
  pixels, after upscaling, never in render-grid pixels.

The first level is part of the bake (`SdfMeshPlanarMerge`): the store keeps it,
every pass draws it and the irradiance trace reads it. It keeps every vertex on a
merged region's outline, a straight run two merged faces share included, and
removes only vertices inside a region, so every outline edge and every vertex
normal is the contour's own and the rasterizer covers each polygon as it covered
the lattice's quads. Dropping the shared run's vertices from both faces would keep
the geometry but have the rasterizer snap the shared edge from other vertices; on
the debug world it would save one part in a hundred of the triangles left, too
little to give up an exact outline for. The one pixel change a merged face can
make is where it meets a separately baked mesh, whose depth test the face's new
rounding can turn, as two coincident meshes' pixels turn.

The coarser levels are part of the bake too (`SdfMeshCollapse`): half-edge
collapses of the merged mesh, so a level is a triangle list over the mesh's own
vertices with their own normals, and the region holds only its indices and
triangle materials, numbered after the merged triangles. A level's error is
measured, not estimated from the quadric that orders the collapses: every vertex
of the merged mesh stays within it of a level triangle of its own material, and
every vertex and edge midpoint of a crease or a material's edge stays within it
of that line as the level draws it, and every level triangle's centroid and edge
midpoints stay within it of the surface it replaces, so no triangle cuts through
a thin rod whose samples it passes between; a collapse is taken only where all
three hold. The chain has a level for each doubling of that budget, from a
quarter of the contour cell to 32 cells (`SdfMeshCollapse.CellShares`). Each draw
chooses its own level, so every copy of a shared mesh draws what its own distance
needs, never what the copy nearest a view asked for. Steps of eight cells left
every copy between two levels' distances drawing the finer one: in the forest most
trees in view drew the oak's quarter-cell level of 60,000 triangles where its level
at four times that error, 15,000 triangles, stays within their pixel.
The lines are measured as lines because a surface measure alone misses an
outline that moves within its face's plane: a triangle filling a notch in a face's
outline holds the notch's vertices at no distance, and the face shows surface
where there was none. Shading needs a bound geometry alone does not give: a
coarse triangle can stay within a pixel of a bumpy surface while its interpolated
normal smooths the bumps away, so a collapse also keeps each vertex's normal within
an angle of the level's normal there that widens with the level's budget: 2 degrees
at a quarter cell, 6 at two cells, 15 at eight and 30 at 32
(`SdfMeshCollapse.NormalDegrees`). That angle is waived only for a vertex nearer
than the level's error, along the mesh, to a sharp turn of its surface
(`SdfMeshCollapse.SharpDegrees`): where the level is drawn the error is under a
pixel, so such a vertex's normal shades no pixel of its own. Without the waiver a
thin part kept its side wall's normals at every level, and with corners locked
the fern's sixteen thin fronds stopped collapsing at 17,342 triangles at 26 mm,
the leaf litter at 14,048 at 171 mm; with both changes they fall to 1,648 and 956
at the same errors. A crease place slides only along its crease with each side
keeping its own vertices; a corner where three faces meet slides along any of its
creases, its other faces taking the neighbour's vertex whose normal lies within the
level's angle, or a vertex made there with their own normal, so a plate thinner
than a level's error closes to a card whose faces keep their normals and a box's
corner stays until its faces' samples let it move. A mesh's open edge never moves,
and no collapse turns a triangle against its normals, which the back-face cull
would show as a hole. A level saving less than a quarter of the finer level's
triangles is not kept. The projection of the error is conservative: the error times the draw's
largest stretch, over the nearest forward depth of the draw's box, at the
sharpest projection of a displacement any point of the box can have (a point's
distance from the eye over its forward depth, bounded for the box by its farthest
reach over its nearest depth, and never past the frustum corner's); a box
reaching the eye's plane draws the merged mesh, or, for a mesh drawn in clusters,
each cluster the level its own box asks (below). Taking the frustum corner's
projection for every draw held a draw at the middle of the view about a third
finer than its pixels need. Glass draws its merged mesh, since its thickness is
the sums of its own triangles' distances, and a frame held for a settled capture
chooses without the previous frame's level, so its still owes nothing to earlier
frames.

Large static unions partition their contour triangles into spatial chunks before
the planar merge and collapse (`SdfMeshChunks`). A triangle stays whole in its
centroid's bin; the chunk's box encloses the whole surface it draws. Every chunk
keeps every vertex on its open boundary during merging and locks it during collapse,
so adjacent chunks keep identical seam edges at independently chosen levels, without
a stitch or a T-junction. The existing pixel and texel rules choose each chunk's
level. The store keeps the pieces; whole-group queries read their combined merged
surface, and the irradiance trace reads the pieces' merged surfaces.

A mesh at least four metres long with enough triangles is drawn in clusters inside
its one draw (`SdfMesh.Clusters`, `SdfMeshClusters`): its triangles split at the
median of their centroids along the largest cluster's longest extent, up to eight
for a tree, each with its box. The collapse holds the places clusters share for its
first two runs (`SdfMeshCollapse.ClusteredRuns`) and collapses the rest whole, so
the mesh's own triangles and its first levels lie cluster by cluster and any mix of
those levels meets edge for edge. A view's selection draws such a draw cluster by
cluster wherever the draw's own box asks a clustered level: each cluster is kept by
the frustum, takes the level its own box asks, and in an occluding view is drawn in
the first phase where it was visible and tested against the pyramid in the second,
each one command of the phase's compact list (`sdf-mesh-occlusion.comp.hlsl`). It is
the one selection path, levels and boxes as every draw has them; a cascade draws the
mesh whole. Options weighed: a chunk per cluster (a draw each, as `SdfMeshChunks`
makes, whose seams stay locked at every level, so a far tree's coarse levels would
carry them), seams locked through every clustered level (sixteen clusters through
three runs: the seams cost the forest stop more than the clusters saved, 17.25
against 17.36 million triangles counted offline), and a cluster hierarchy over each
level (Nanite's group-lock-simplify-recluster, a second builder beside the collapse).
Eight clusters through two runs took the forest stop's main view from 17.36 to
15.26 million triangles selected, counted offline with no occlusion, at a cost of a
few percent more triangles at the two clustered levels.

The lights follow the same rule: each view shades only the lights that can
reach a surface it shows (`SdfLightSelection`), tested with the same
`CameraSnapshot.MaySee`, a light's sphere of range against the view's frustum.
Skipping one changes no pixel, since a point or spot light's falloff is exactly
zero at its range (below). The views pass narrows that mask again for each 8×8
tile it shades (`sdfViewsTileLights`): a light is kept where its sphere of range
meets a box about the tile's hit points, and a spot where its cone also meets
them, and a screen where some of those points lie in front of its face
and its picture is not black, so a pixel walks only the lights that reach near
it. The boxes hold the
very points the light stage shades, so a tile's mask changes no pixel either,
and no light can pop at a tile edge. A tile also leaves out the traced lights
its pixels' probes do not see
([below](#a-pixel-walks-the-lights-that-reach-it-and-that-its-probes-see)).

Work that changes every frame updates less often where it is far or small on
screen (the owner's request), by the same rule: a reduced rate is a visible
trade-off, so each switches only where a held update jumps by at most two
pixels on screen for the speed it is sized for (`SdfUpdateRateTiers`). A body's
pose evaluation updates at least 30 times a second at or below 30 pixels per
metre, and likewise at least 15, 10 or 5 times a second at or below that many
pixels per metre (a far body would otherwise pose on every frame slower than
its floor), its root followed every frame, its pixels
taken in the view that shows it largest, a window's or a camera screen's view
counted by its share of the display and one the display shows none of not at
all; a nested
portal or session view renders at least 30 times a second at or below 120
display pixels high, at least 15 at or below 60, 10 at or below 40 and 5 at or below 20; a screen's source uploads
at least 30 times a second once shown at or below its own height and at least
15 at or below half of it. The far shadow entry draws its moving casters at the
rate its world authors (`SdfFarShadows`), every frame where none is authored
([a world's shadows](#a-worlds-shadows-are-drawn-once-and-cost-what-moved)).

A tier is a floor held by presentation time, since the two-pixel bound holds
only if the content really updates that often: a rated item updates on the
first frame where waiting one more frame, estimated from the latest frame's
span, would pass its period (`PresentationRate.Holds`). Counting frames of the
pacing target instead lets the real rate fall with the frame rate: paced at
141 Hz on a variable-refresh display but rendering 70 frames a second, a
five-frame hold is 14 Hz and four-pixel steps. On a fixed signal the period is a
whole number of refreshes rounded down, so the cadence stays even and never
falls below the tier, and a steady 60 Hz holds the same frames as a two- or
four-frame divisor. Off a grid the comparison allows a millisecond for the
jitter of a sampled frame time, without which a steady 60 Hz on a
variable-refresh display refreshed the far cascade on three frames of every
five instead of every second one. Frames that land within a quarter of a step of
the pacing cadence (`PresentationRate.PacedFrameLow`) are counted in whole
pacing steps as a fixed signal's are, since summing their jittered spans at an
integer ratio of the period (60 Hz frames, a 15 Hz tier) flips an interval
between n and n - 1 frames and walks two items that took a tier half a period
apart onto one frame; a frame far from the pacing step (a hitch, a display
running off its target) is counted by its time.
A tier above the display's rate holds nothing. Under
lockstep the period is whole ticks, so a capture's frames do not depend on the
display. A cap is the other meaning of a rate ("at most N Hz": an authored
refresh, or a machine's own 59.7 Hz) and stays counted in presented frames,
rounded up (`PresentationRate.FramesAtMost`); the two never share a rounding
rule. Everything is presentation: the simulation ticks every body and every
machine runs at its own rate, so game timing, audio and replay hashes do not
move. The levers extend the per-pass cadence and the render graph's refresh
(`RenderGraphRefresh.AtLeast`), never a second scheduler; `world.rates`
switches each for comparison and prints each lever's longest interval between
updates at each tier against the tier's period. Rated items spread over a
tier's period by a lead on the same floor (`PresentationPhases`), which only
moves one update earlier and never onto a step's frame, so the spread costs no
rate and needs no clock of its own ([visibility](../plans/visibility.md)).

## A tile whose inputs stand shades one frame in four

**The problem.** A still view shades every pixel on every frame although
nothing its shading reads has changed. Thinning the samples in space, one of
each 2×2 cell shaded and copied to the other three, cannot converge on the
picture full shading shows: a pixel's window keeps one gather of its 3×3
samples for each jitter phase, a copied sample changes every phase it enters,
and keeping the true phases would take a store of every render sample at every
phase. A thinned tile also needs its pixels to agree (one draw, one material,
one plane, a lobe no narrower than a bound), which at rest leaves most of a
furnished room at full rate.

**The ruling.** A temporal view holds whole tiles in time. See the
[controls and counter rows](../rendering/sdf/handbook/frame-rendering.md#temporal-reconstruction).

- **A held tile shades whole on its turn,** through the same bins and kernels
  as any tile. There is no second sample pattern, kernel or filter, and the
  phases its windows store are the ones shading every frame stores, so the
  converged picture is equal by construction.
- **A cause is an input that changed, never a capability.** The surface pass
  surveys each tile from the settle mark the preceding resolve left for each
  pixel and from the draws. A glossy material, a program or an edge between
  two draws holds like anything else while nothing it reads changes. Every
  surveyed tile counts in exactly one row of the bins pass, so a wrong
  decision shows in a counter.
- **A phase is gathered only from samples shaded together.** A pixel whose 3×3
  reaches a held tile stores no phase that frame. The tiles take their turns
  in blocks of eight by eight, whole groups of every pass that reads the
  decision, and the blocks shift so that every pixel stands inside one
  through every phase.
- **A tile beside a cause shades from the next frame.** A tile holds on a
  licence the frame before granted: neither it nor a tile beside it named a
  cause, and no glass showed within reach (its shading reads the lit image up
  to 24 render pixels from where a glass pixel looks). The tiles about a tile
  therefore know a frame ahead whether it shades, which is what lets a held
  tile do part of a shaded neighbour's work.
- **A held tile lights the margin its neighbours read.** The views filter
  averages occlusion and shadows over a window from two pixels before a
  shaded pixel to one past it, so a held tile's pixels within that reach of
  a tile expected to shade take their lighting jobs, in whole cells so each
  cell elects the representative it elects when every tile shades. The
  filter is then exact, and a held tile costs its margin and nothing else.
- **One decision, made before any lighting.** The surface pass decides as it
  surveys, ahead of its own occlusion and shadow jobs, and writes the
  decision in the tile's word. The probe lookup, the reflection pass and the
  bins pass read it there; the filter, views and the resolve read the copy
  the bins pass leaves in each tile's decision word. No pass decides again.
- **Compact before dispatch.** A held tile is left out of the lists, so no
  group runs for it: leaving three quarters of a wave idle measured as much
  as shading every lane. The filter and views stay two kernels, since a fused
  kernel measured slower: its program-specialized jobs lost occupancy.
- **A moving view carries the history, never an old sample.** A held tile's
  lit samples, air and reactivity are those of whatever stood at that place
  on the screen when it last shaded, so under a moved view the resolve reads
  none of them: a pixel whose sample is held shows its reprojected history,
  which the resolve's own receiver test proves for that pixel against this
  frame's visibility, and the sky pass derives its air from its distance.
  What may be carried is authored (`detail`, `lobe`) and neutral at zero,
  where a moving view shades every pixel. A disocclusion or a moved draw has
  no history that passes the test, so its tile shades the frame it appears.
  [The checks](../plans/frame-budget.md#a-held-tile-in-motion) are open.
- **No new history.** The survey's two frames share one word a tile, a half
  each by the parity of the frame, and a settled pixel's detail takes the
  bits of its receiver word that held a weight a settled pixel does not
  need.
- **A view that cannot hold pays nothing for the hold.** Without bins or
  without a history the fragment binds no rate tiles and the surface pass
  writes no survey. At `interval` 1 a binned temporal view reads no history
  and decides nothing; its survey writes only whether a tile shows one
  material and whether a draw in it moved, which the bins pass and the
  resolve would otherwise each read again from every pixel.

## A world's shadows are drawn once, and cost what moved

**The problem.** Cascades a view draws for itself, fitted to the slice of the
frustum in front of its camera, cost every view a full set and end their hold
whenever the camera turns or walks. Measured that way on the RTX 4070 at 2560
by 1440, the shadow passes summed over a frame's views cost 3 to 15 ms of the
debug world's route (9.1 + 4.7 + 1.3 ms at the garden painting), the main view
alone 3 to 6 ms, and one distant redraw about 7 ms per secondary view. The
debug world is a light scene; that cost names an architecture, not a tuning.

**The ruling.** A world has one shadow solution (`SdfWorldShadows`), owned by
its residency's tables and drawn by the residency's per-frame upload, ahead of
every view's submission, never by a view's graph. Every view binds the same
layers and reads the same cameras. The entries stay the cascade set the
surface pass already reads (near, far, secondary, distant: `SdfMeshShadowCascades`),
so the receiver side, its PCSS filter, its exit layer and its glass extinction
are unchanged; what changed is who draws them, from where, and when.

- **Anchored to the world, not to a camera's facing.** Each entry is an
  eye-centred square snapped to a grid of an eighth of its reach
  (`SdfMeshShadowCascades.CellOf`, `HalfExtentOf`), so a turn moves nothing and
  a walk moves an entry only at a cell crossing. At the views' fields of view
  the eye-centred square is no larger than the frustum slice's bounding sphere
  it replaces (18 m against 23 m for a 16 m near reach at 70 degrees and
  16:9), so nothing is given up in texels.
- **Anchors serve every view.** A world shown on many screens is a world
  looked at from many places. Views whose eyes share a near cell share an
  anchor (near, far and secondary entries); a view elsewhere takes an anchor of
  its own, up to `SdfWorldShadows.MaxAnchors`, past which it reads the nearest.
  The distant entry is one for the world. An anchor no view reads keeps its
  layers for a while and then gives them back. A view whose quality skips
  shadows takes no anchor, and an anchor's texels follow its view's quality.
- **Cached, and redrawn only for what changed the whole.** An entry's layers
  are drawn whole only when the light turns past the entry's tolerance, its eye
  crosses a cell or its texels change. Between those, the near, far and
  secondary entries redraw by rectangles what moved, and the distant entry,
  which follows no motion, redraws by rectangles only its static casters'
  changes, which the tables' staging names once with their boxes
  (`SdfWorldShadows.CasterChanged`).
- **Scheduled for the world, never in one hitch.** Every whole redraw is drawn
  in shares, each a part of the draw list (`SdfMeshOcclusion`'s slices), and
  the world admits every entry's shares together: each upload draws the shares
  that fit its vertex budget (`SdfWorldShadows.UploadVertices`), redraws under
  way first, then entries no view has seen drawn, then by anchor and entry
  (far, near, secondary, distant). An entry's shares follow the vertices its
  last redraw measured (the selection's vertex words, read back with every
  shadow drawing), never fewer than the authored far period or distant
  `frames`. A world first shown therefore fills its shadows over a few frames,
  the place the player stands in first. A redraw of an entry no view reads
  draws into its own layers; one of a standing entry draws into a pair lent
  from the world's spares, which takes the entry's place when its last share
  lands, the old pair returning to the spares, so no copy and no per-entry
  back layer exists.
- **Moving casters cost the rectangles they sweep.** Every draw record a
  staging changes reports the box it held and holds (`SdfWorldTables.NoteMotion`,
  the motion scopes' one door). Each entry that follows motion judges the caster
  against where it last drew it, in its own texels; once it has moved a texel
  (`SdfWorldShadows.MoveTexels`) across the plane or along the light, the entry
  owes the rectangles where it was and where it is, merged into at most
  `MaxRectangles`. The upload clears each rectangle and draws every caster in
  its box again through a viewport of its own, from the camera of that
  rectangle of the plane, so texels land where the whole camera puts them. The
  debug world's staging reports thousands of changes a frame (most of its draws
  carry the dynamic flag), which is why capability (`SdfMeshDraw.IsStatic`)
  could not be the split; so a change first meets one comparison against the
  box the entries last judged its row by, and one that stays within the finest
  standing entry's texel of it reaches no entry. A grass blade swaying less
  than a texel costs that comparison. A redraw under way owes its own layers
  the places a caster was and is, which become the entry's owed rectangles when
  it lands.

**Authored, with neutral defaults.** The light turn an entry tolerates is the
author's (`farShadows.turnDegrees`, `distantShadows.turnDegrees`); where none
is authored it is the turn that moves the shadow of a caster as tall as the
entry's reach by a share of the penumbra the surface pass draws for it
(`SdfWorldShadows.PenumbraShare` of the filter's radius, which follows the
light's size up to `SdfKernelInterfaces.MeshShadowFilterTexels`) and a texel
besides. A held layer's step is then a small part of the softest edge it
shows, so a light with size holds for a second or more of a turning day where a
one-texel rule redrew a few times a second; a light with no size holds through
a texel. A far moving caster's shadow lags by at most the authored far period.

**Options weighed.**

| Option | What it gives | Why not, or not yet |
|---|---|---|
| Per-view cascades held between refreshes over a static layer | Little change | Fitted to each camera: every view pays, and a walking camera ends the hold |
| Shadows straight from the distance field: cone or soft traces against a global field or its bricks (Wright 2015, <https://advances.realtimerendering.com/s2015/DynamicOcclusionWithSignedDistanceFields.pdf>; Epic, distance field soft shadows, <https://dev.epicgames.com/documentation/unreal-engine/distance-field-soft-shadows-in-unreal-engine>) | Light motion is free; softness is the cone | The frame rasterizes baked meshes and keeps no world-space field ([the frame does not interpret SDF programs](#the-frame-does-not-interpret-sdf-programs)); a clipmap of bricks fine enough for 10 cm walls is a new content source, leaks through thin architecture at affordable voxel sizes ([illumination](../plans/illumination.md)), misses authored meshes and skinned bodies, and costs every pixel of every view every frame |
| Hardware ray-traced shadows through the probe trace's acceleration structures | No light-direction cache at all | Cost follows pixels, not motion; soft shadows need a denoiser; the structures are the probe scene's, not rebuilt for moving bodies every frame; a fallback is still a shadow map. Kept as the answer where no map reaches ([illumination](../plans/illumination.md)) |
| Virtual shadow maps with cached pages (Epic, <https://dev.epicgames.com/documentation/unreal-engine/virtual-shadow-maps-in-unreal-engine>) | Resolution where receivers are; pages cached | Page tables and a physical pool are a large build; a moving sun invalidates every page as it does here. The rectangles are the page invalidation of that design at the granularity Puck can afford now; a paged pool is the next step if anchor memory binds |
| **Cached world-anchored maps, shared by every view, updated by moved rectangles (chosen)** | Costs what moved and what the light's turn forces, once per world | Light turns still redraw whole layers, held through a share of the penumbra and spread over frames by the scheduler |

**What enforces it.** `SdfWorldShadows.Decide` is the one door: it chooses each
entry's work for the upload about to be submitted and the cameras receivers
read after it; `Record` draws exactly that work; `Submitted` commits it, so a
camera no submitted upload drew is never read, and the decision freezes for
the rest of the frame once its upload is submitted. The layers a view binds
come from the same decision (`ViewOf`): a lent pair is bound only from the
upload whose share completes its redraw, and the views' binding revision moves
whenever the bound pair changes. No view's fragment holds a
shadow pass or storage (`SdfWorldPackage.NativeFragment`), so nothing else can
draw one. A view's surface pass folds `ContentRevision` into its signature, so
it renders again exactly when a layer it reads changes. Where the guarantee
stops: a caster no box bounds (a seeded motion history, an unboxed draw) owes
the whole layer, and a far moving caster's rectangles wait for the far period.

## One change record answers what changed since an endpoint

**The problem.** Several systems each worked out what changed since they last
looked: the GPU tables, the shadows, the indirect light, the bake, navigation
and the authority's install. The owner's rule is that one mechanism answers a
shared question in its home and every consumer reads it
([AGENTS.md](../../AGENTS.md#how-the-engine-is-built)). The change record is
that answer for "what changed since my endpoint", at two granularities:

- **Which rows of a table changed since my endpoint?** Asked every frame by
  each GPU table's consumers (the residency's tables, each view, the dresser),
  which may skip frames.
- **Where did the static scene's casters change since my endpoint?** Asked by
  a consumer that holds a drawing of the static scene across frames and must
  redraw only where a caster changed: the distant shadow map.

Three questions look like these and are not, so the record leaves them out:

- **Is this the same field?** `SdfProgram.Of` and `SdfProgram.SharesField`
  answer identity, not change: a program built again with equal content is the
  same program, and the bake's `Adopt` and the far product's `Take` read that.
  Nothing there has an endpoint to read a change since.
- **Which compiled products does a document edit reach?**
  `WorldDocumentInputs` names the parts of a document a product read and the
  parts an edit changed, on the authority, at the granularity of document
  members. It is the authority's own door for an edit (below) and stays one
  mechanism.
- **Where does the authority's contact differ?**
  `IRegionalContactField.TryDifference` runs in fixed point on the authority,
  and navigation trusts its answer to rebake only part of a domain. That answer
  must be exact: a partial rebake must equal a whole bake, or a replay from the
  document diverges from the live session (AGENTS.md rule 4). The analytic
  field answers it exactly, since a query visits only the colliders near it.
  The SDF field (`WorldSolidField.StaticField`) does not implement it, so a
  navigation domain over a field rebakes whole. Bringing it in needs a field
  part whose difference is proven exact against a whole bake, which is
  navigation's own work, not a presentation record's.

**Rows.** A table's producer writes one bounded journal of the rows each
frame changed (`GpuChangedRows`, in `Puck.Abstractions.Gpu`): a ring of
frames, each a set of row runs or "every row". A frame publishes only the
read-only face (`GpuRowChanges`) with its serial. Each consumer keeps its own
endpoint (`GpuRowCursor`, or `GpuSharedChangedRows` across threads) and collects
the union of the frames in `(endpoint, captured serial]`; a frame owing every
row, an extent change on a dense table, or an endpoint older than the ring
answers with the whole table. A consumer commits its endpoint only after it
consumed the runs. This is the one mechanism for the scene emitters' draw rows
(`ISdfSceneEmitter.MeshDrawChanges`), the dynamic transforms
(`SdfMovedTransforms`), the row table (`SdfMeshRows`), the composition's copy
roots and the bodies' rows. An emitter's per-pack list of rewritten copies
(`ISdfSceneEmitter.MeshInstanceChanges`) is that journal's input: the
composition reads it in the same capture and owes those rows into its own
journal. A copy's row in that journal is its index in the frame's copies, which
it keeps for as long as any emitter's roster holds it, whatever joins or leaves
a roster and however an emitter orders its own list
(`SdfCompositionFrameSource.SeatCopies`): a copy that joins takes the index of
one that left, an index no joiner takes takes the last copy, and a copy two
rosters hold, or one roster holds twice, is one copy at one index until its last
roster lets it go. So a change of
rosters costs every consumer of the copies (the bake's copy index, the dresser,
the transform table's root rows) the copies that joined, left or moved, never
the copies laid after them.

**Boxes.** The residency's tables stage every draw record a frame changed in
one place (`SdfWorldTables.StageChangedDraws`, with `Unname` for a row that
goes), and every look entry it changed in another (`StageChangedEntries`, which
hands each row naming a changed entry to `NoteRowLook`, the same consumers a
record's change reaches), and every change to the static scene's casters is named there once,
with the box the caster held and the box it holds
(`SdfWorldTables.StaticCasterChanged`): a static draw added or removed, one
whose world placement, shadow flags, clip or mesh changed
(`SdfMeshDraw.SameCaster`, which leaves out a bake group's tier swap and what
only addresses a draw, such as a copy's roster slot), a static copy whose pose
moved while its record stood, and a landing a drawing of the
casters may lack (the caster state beside each row, which `CastersRead` keeps).
The same staging names each record's change with its selection boxes
(`SdfWorldTables.NoteMotion`), which the motion scopes and the cascades read.
One staged change therefore carries two views of itself, and each consumer
reads the view it shows:

- the motion scopes and the near, far and secondary cascades read every change,
  tier swaps and poses included;
- the distant map reads only caster changes, so a tier swap the view or the
  memory budget makes, an eviction and a moving body cost it nothing.

**How a consumer that skipped frames reads every change.** A row consumer
collects through its cursor, as above. A box consumer is attached to the door
for its whole life and accumulates what the door hands it until it draws: a
cascade entry's owed rectangles (`OwedRects`) are its record since its last
drawing, a whole redraw is a new endpoint that answers everything before it,
and what changes while a redraw is under way is owed to that redraw and becomes
owed when it lands. An entry no view reads keeps accumulating, so it owes on
its return what changed while it was idle. A caster's box is read from its draw,
whose matrix a static draw keeps as its world placement even where a rigid
copy's root row poses it, so a change no box bounds is only a mesh with members,
which owes the whole layer.

**The invariant.** No consumer misses a change to what it holds. For rows the
journal enforces it: a cursor never collects a window the ring cannot prove,
and anything unproven is the whole table. For boxes, the staging is the only
writer of a staged draw (`m_stagedDraws`) for a changed or removed row, both
where it writes a new record and where a copy's pose moved while its record
stood (`SdfMeshDrawDifference.Slot`), and the caster test sits beside each
write, so every change that moves a held drawing's casters passes the door. It
rests on a static draw's matrix being the pose its slot's row holds, which the
composition keeps by writing a copy's transform into its root row
(`SdfCompositionFrameSource`) and the dresser by drawing the copy at that
transform's matrix (`SdfMeshInstance.Matrix`).

**The edit door.** An edit (an attachment, a stroke, an undo or a redo) is a
mutation through the authority's one install door
(`WorldDocument.TryStageDocument`, then `InstallRequest`). On the authority it
is recorded once, as a journal entry, and the parts of the document it changed
(`WorldDocumentInputs.Changed`) choose which compiled products are built again
(`WorldDocument.PlanProducts`). Clearance reads the material the edit adds
(`WorldConstructionClearance`). On a client the edit arrives as the delivered
document. The emitters compose the changed creation again, the bake builds
again each group whose key the change moved, and each draw whose mesh changed
is a staged change through the box door. So every presentation consumer reads
the edit through the one door: the motion scopes, the cascades, and the
distant map, which redraws only the rectangles of the changed groups instead
of its whole layer. The indirect light reads it through its own trace.

**What each system became.**

| System | Became | Why |
|---|---|---|
| Scene emitters' change lists (`MeshInstanceChanges`, `MeshDrawChanges`) | Readers and writers of the row journal | One mechanism (`GpuChangedRows`) |
| Scene emitters' revisions (`RevisionComponentCount`, `WriteRevision`) | Left out | They say a program must be composed again, which is the field-identity question |
| `SdfMovedTransforms` | Reader and writer of the row journal | One mechanism |
| `SdfWorldTables.NoteMotion` | The box door's selection view | Named once at the staging, read by scopes and cascades |
| The static casters' revision (a counter in `SdfWorldTables`) | Deleted | The box door's caster view (`SdfWorldShadows.CasterChanged`) replaces it: the distant map owes the changed casters' rectangles rather than redrawing whole when the counter moved, and a view signs with what it reads of the shadow layers |
| `SdfMeshIrradiance.ChangedBoxes` | Left out, for now | It compares what the light traced, which holds a group's floor where the floor stands and leaves out meshes whose words do not stand (`TraceDraws`); the staged casters are another set. The diff runs beside a whole scene build on the worker, so it costs no more than the build it rides. Reading the box door instead is open in [the change record plan](../plans/change-record.md#steps) |
| `SdfProgram.Of`, `SharesField` | Left out | Identity, not change |
| `WorldDocumentInputs` | Left out, as the authority's edit door | Document parts, on the authority |
| `IRegionalContactField.TryDifference` | Left out | An exact answer on the authority, which the SDF field cannot yet give |

## A draw record names a look entry

**The problem.** A mesh draw's record held, per copy, everything its bake
group's look decides: the mesh piece's words, the box its bounds make, the
detail band and the material. A change of a group's look (a tier swap, a floor
coming or going, a retier's adoption, a store move of its mesh) therefore
rebound every copy's row in the dresser and restaged every record in the
tables, about 3.4 µs a copy on the RTX 2060, and look changes were about three
quarters of all row churn on the highland's route. A floor crossing changed the
group's stride and relaid every placement.

**The decision.** A record (`SdfMeshRecord`) holds what one copy alone decides
(its pose, carry, clip, flags, keys, displacement handle, bend, thinning,
selection flags, generation, the copy's palette offset, and the growth its
deformation adds to a box) and names a **look entry** (`SdfMeshEntry`, the
entry layout of `SdfMeshRecord`): the piece's mesh words and flags, the look's
material, the entry's generation, the mesh's box and the band. Every placement
of a group names its group's entries, one per piece slot; a copy's own mesh, a
host draw and every row of an undressed list own an entry each. A change of
look writes the group's entries (at most its stride) and no row; a store move
of a mesh restages the entries naming it. The entries are a region of the
residency's tables beside the draw records (`sdfMeshEntries`), residency-local,
while the store stays the shared physical placement.

- **The look an entry holds is the look the bake shows.** The bake alone
  decides when a group's draws move to another product: its ahead products,
  their bounded exchange and their yield to a coarser tier, the in-place
  exchange of an exclusive predecessor, and the floor's fallback on eviction.
  The dresser publishes that look as the group's entries, and every input of
  that look moves only with a touch of the group, so a dress that skips an
  untouched group skips no change: the trace judge's verdict reaches the look
  only when a frame takes it and touches the groups in one step
  (`TraceVerdict.Declined`), and an appearance that moves a material's emission
  touches them too. The tables stage
  an entry absent where its mesh does not stand under the store's gate in the
  same staging, as a row was. There is no second handoff in the tables. The
  ahead path keeps its own names; the store names a mesh once an entry, and
  the exchange tests that a group's entry run alone names what it reclaims
  (`ReplacesMeshEntries`).
- **A record reads its mesh only through its entry, and an entry shows a mesh
  only while it stands.** An entry draws by one flag (`EntryShowsFlag`), so an
  entry of zero words, a record naming none (its entry word is the index plus
  one) and an index past the table all read as empty
  (`sdfMeshLookWord`, `SdfMeshRegion.Shows`); the hit door, the selection, the
  particles and the reprojection reject such a draw before reading an address.
- **One box.** Every reader derives a draw's world box the same way: its
  entry's object box grown by its record's deformation (the displacement's
  growth, `SdfDisplacementGrowth`, then the bend), placed by its pose and carry
  with the Gershgorin stretch (`SdfMeshBox.ObjectBox`, `SdfMeshRegion.ReadBox`,
  mirrored by `sdfSelectionBox`). A skinned draw keeps its placed world bound in
  its record's bound words, which the tables write as its members move, with
  the blend reach, the overlay union and the unbounded fallback as before.
- **Generations cover the entry's lifetime.** Every history (visibility, level
  hysteresis, clusters, reprojection's tag) keys on the record's generation
  plus its entry's (`sdfMeshSurfaceGeneration`). An entry index counts its
  generation up by one whenever its surface starts anew (another mesh, a return
  from absent or empty, another occupancy of its index) and keeps its count
  across its occupants and its retirement, never for an address-only move; an
  index of another roster showing the same surface at the same occupancy keeps
  it, so a producer handing a new list each revision resets no history. The
  record's generation stays through a change of look, so a tier swap keeps the
  copy's pose history continuous, and steps when the row names another entry
  index, by as much as keeps the sum one past the one the row drew modulo the
  reprojection tag's period (`SdfMeshRecord.SurfaceTagPeriod`). So every change
  of a draw's surface steps the sum by one, and its nine-bit tag repeats only
  after a period of changes, as a per-row count did.
- **A change of look that changes how a record is written restages it.** A
  record reads its look's mesh for whether it is skinned (its bound words and
  the skin-bound, unboxed and slot-box flags) and whether it has vertex
  members (the dynamic flag) (`SdfMeshRegion.RecordFacetsOf`). A change of look
  between meshes that differ there writes the records naming the entry again;
  every other change of look writes none.
- **An entry change is a dependency event.** The rows table journals entries
  apart from rows (`SdfMeshRows.EntryChanges`), and a consumer that derives
  anything from a row's look collects both journals through one door
  (`SdfMeshDraws.CollectResolved`): the irradiance scene's key and trace
  estimate re-key the rows naming a changed entry. The tables hand each row
  naming a changed entry to `NoteRowLook`: its motion (the box it stood at and
  stands at, the reshape the shadows owe, its slot's union, a skin's bound), its
  static caster (`SameCaster`'s exemption for one group's tiers under one trace,
  and the absent caster's epoch), its bent box, its posed vertices and its glass
  membership. A changed static surface owes its damage at every placement, so
  this stays per row, counted (`sdf.instances.entries.rows-visited`), and costs
  a box and a judgement a row rather than a rebind and a restage. An entry
  retired past the table's extent feeds its rows the loss of its look before
  its words go, and an entry the region holds again after a refused growth
  feeds the rows already naming it, with the empty look as the one before.
- **Stride and pages.** A group's stride is the most pieces any of its looks has
  had: it grows with a look of more pieces (one relay of its placements) and
  shrinks to its look's pieces once its looks have stayed under it for
  `SdfMeshDresser.StrideShrinkDresses` dresses, a group that stands unchanged
  meanwhile being visited when its shrink comes due; a slot past the look's
  pieces names an empty entry, which every reader of a resolved draw takes as a
  draw with no mesh. Empty slots past half the allocated rows lay every
  group again from empty. A group's placements lie in pages (`OwnerState`'s
  pages, each a run of placements at the stride), so growth adds a page of half
  again the room and moves no placement, an empty last page with a page's room
  of slack before it is freed, and pages holding more than three times the
  placements are laid again into one. A tick-locked frame lays each group as a
  rebuild from empty does: one page of exactly its placements' rows in the
  copies' order, at its look's pieces, entries and pages allocated in group
  order.
- **Adoption** (a retier's replacement taking its predecessor's place, under the
  same program, an unlisted predecessor and `SameBinding`) hands over the
  entries, pages, placements and stride together, retargets the rows' bindings
  and writes the replacement's look into the entries; a group drawn once
  rebinds its one placement, whose rows carry the group, or for a group drawn in
  pieces each piece, as their identity.

**The invariant, and what enforces it.** Every live row names a live entry, and
every entry of a group holds the look the bake shows for it. `SdfMeshRows.Writer`
enforces the first (a row may name only a live entry, an own entry lives exactly
as long as its row's own look, and an entry a live row names is never freed);
`SdfMeshDresser.DressGroup` is the one writer of a group's entries and rows and
writes every entry whenever the look moves; `SdfWorldTables.StageChangedEntries`
is the one place an entry is staged live or absent, under the store's gate. The
row checks (`world.rows check on`) rebuild both from first principles: the
dresser's entries from the bake's looks and its rows through those entries
(`CheckDress`), and the tables' entry words, record words and both generations'
transitions, with the device's entry region read back beside its records
(`CheckMeshRows`, `sdf.rows.check.entries.*`).

## Surface visibility terms and stacked glass scale with where they change

The surface group reconstructs each hit once. For ambient occlusion and
each shadow role, `sdfSurfaceElect` picks one served pixel per cell, rotating
the starting position in temporal views. A pixel takes its own job if the
representative misses its tangent plane or turns too far from its normal.
The group compacts those jobs by kind. Views applies the plane-aware 4×4
window to the answers at the selected pixels.

The occlusion taps read the mesh visibility target or one of its four
reductions. The pyramid writer and reader use `sdfMeshPyramidLayout` to
keep the first word and tile pitch of each level while checking which
levels fit. Each tap still reconstructs the chosen pixel from its stored
coordinates and ray distance.

A shadow job selects one cascade, measures how much of the receiver's own
plane to trust, and tests the shadow block. Lit and umbral jobs finish
there. The same lane filters an unresolved receiver with the projection
and plane adjustment that classified it. Compaction ends at the election.
A second queue either holds a receiver per pixel per role in group memory
or makes the reader reconstruct the receiver.

A bound at the contact floor fixes the width. A bound of one texel or less
always selects the full spline. In both cases blocker distance cannot
affect the filter. Other jobs use the harmonic mean gap of the blockers
on the rotated spiral. Each tap contributes at most one unit of bilinear
weight. The sum of weight divided by gap can only grow. If that partial
sum already limits the width to the spline even with twice the total
possible weight, the remaining taps cannot affect the answer.
See [shadow sampling](../rendering/sdf/reference/shading-ao-shadows.md)
for the tap budgets, coverage, and glass transmission.

Stacked glass (`SDF_GLASS_LAYERS`, `passes/sdf-glass-stage.hlsli`) previously
priced its indirect jobs against all scene shade programs, dispatched the
interpreter alongside specialized pipelines, and repeated wave light culling,
full light walks, sky reflection lookups, 8-tap frost discs and 16-corner
`sdfMeshProbesAt` volume gathers on each interface behind the nearest and again
in starting media. `SdfWorldTables.GlassShadePrograms` now prices the glass plan
only against programs referenced by glass materials, and when all programmed
glass materials resolve to one specialized pipeline (`GlassSingleShade`,
`SdfGlassSingleShadeBit`), `SdfGlassRecorder` skips the interpreter dispatch and
the 5-layer `sdfGlassProgramMaterial` prepass while non-glass border pixels exit
before ray unprojection or light culling. `glass-shade` narrows the wave's light
and occluder masks once per ray before the interface loop and reuses the nearest
interface's spatially resolved probe slots (`glass-probes`, with the camera
probe as the unanswered fallback) across every farther interface and starting
medium, removing `sdfMeshProbesAt` from the glass shading kernel. Parallel
interfaces of matching program, roughness and wrap behind the nearest (including
`cel+ink` stained glass) reuse the nearest layer's diffuse irradiance,
highlights, rim, linework and environment reflection directly while still
integrating their own Beer–Lambert absorption, paints, refraction offset and
Fresnel transmission; curved or tilted inner interfaces re-orient the resolved
probe slots along their own normal and reflection direction and walk only
specular lobes when unprogrammed and visible through nearer panes. Frost blur
skips extra taps below one pixel of spread, where hardware bilinear sampling on
`lit` already covers the footprint, and scales with blur radius up to
the taps the view's tolerance asks of a frosted interface
(`SdfSurfaceQuality.GlassFrostTaps`).

The cell a light term serves and the taps it reads are the view's tolerance's
([quality is a tolerance](#quality-is-a-tolerance-against-the-reference-image)),
packed into `passGroup.surfaceQuality` beside the one look `SdfSurfaceQuality`
authors, the contact-hardening floor (`render.surface` and a quality preset's
`surface` row), never as shader constants. A caster smaller than the spacing
of the samples can escape every tap at the elected receivers. The window
can recover it only where a neighbouring job sampled it. A curved inner
glass interface behind a pane re-projects indirect light from the nearest
interface's resolved probe slot.

## A pixel walks the lights that reach it and that its probes see

**The problem.** The views pass visits lights a pixel at a time: each visit
loads the light, evaluates its reach and its visibility, and runs the
material's light response, an authored light phase included. Reach alone does
not bound that walk indoors. A fixture's range is sized by the darkest exposure
the world takes, so in the hall it crosses the walls and floors about its room,
and a mask of the lights whose range and cone meet a tile's hit points holds
the fixtures of the rooms beside, above and below. At the lift lobby that is
15.9 lights a pixel, of which the irradiance volume's probes see 4.7 from the
pixel; every other visit would end in a probe share of exactly zero, after the
whole of its work.

**What already held each light's visibility.** Nothing in the frame traces a
light. The key light's shadow is the world's cascades, drawn once per world and
filtered in the surface pass
([above](#a-worlds-shadows-are-drawn-once-and-cost-what-moved)). A static point
or spot light's occlusion is the volume's: each probe holds a bit for every
traced light it sees, traced in the background, and the probe lookup already
writes, for each cell of pixels, the lights any corner of its gather sees
([global illumination](#global-illumination)). A walk that reads those bits
one light at a time has already paid for the visit.

**What was weighed.**

| Option | What it would give | Decision |
|---|---|---|
| Cull each tile's lights by the probes' bits as well as by reach | The walk visits the lights that reach the tile and that some pixel of it can see. The data exists, per world, cached, and costs the tile a few words of the probe record | Built |
| A shadow map or cached visibility image per fixture | An exact shadow edge for every fixture | Not built: memory and redraws for every fixture (the hall holds a hundred), to answer what the probes' bits already answer at the volume's resolution. A fixture that needs a sharp shadow takes a shadow slot, as a second directional does |
| A world-space grid of light lists (froxels or a hashed grid) in place of the tile's boxes | The same reach cull, built once for a view | Not built: it holds no visibility unless each cell stores light bits, which is the probe volume. The tile's boxes already bound the exact points shaded |
| A per-pixel early-out only | No visit's light phase runs for an unseen light | Built as the rule's enforcement (below), but not enough alone: a wave runs the walk's steps for every light any of its lanes keeps, so the saving comes from the tile leaving the light out |

**The rule.** A traced point or spot light adds nothing at a surface where
its share of the probes about the surface is exactly zero. The default response
already gave no light there (its visibility is the share times the ambient
occlusion); the light phase's door answers no light before it runs an
authored program (`SdfLightInputs.none`, tested in the generated
`sdfShadeLightPhase`), so a program's light phase cannot rely on running for a
traced light its surface's probes do not see, nor for a ranged light (a point,
spot, line or face light) whose `reach` is zero there, nor for a light of no
strength of any kind, which neither the light grid a tile's lists come from
(`SdfLightGrid`) nor a view's selection (`SdfLightSelection.Reaches`,
`SdfViewLights`) holds. A pixel that walks no tile list visits its view's
selection, each side's set bits, so every light it leaves out is one a ranged
light's reach or the view's cutoff makes add nothing anywhere the view shows. On that rule a tile leaves out every traced
light the probes about none of its shaded pixels see (`sdfViewsTileLights`,
`sdfViewsCellSlotRef`, `sdfViewsPixelExtraSlotRef`). A directional and an
untraced light (one that rides an anchor, or a screen a surface transform
carries) are never left out this way: a directional's visibility is its
cascades' wherever they hold the point, and the other has no bits.

**Screens and emitter faces are lights of the one list.** A screen walked from a
mask of its own, which no probe answer narrows, lights through walls within its
range, and glass and occluder tests each need a second path for it; at the
gallery's toybox, facing twelve deck screens, such a walk doubled the views
pass. Each resident screen slot has a face light in the lights table
(`SdfLightKind.Face`, `SdfWorldTables.Lights`, at the frame's light count plus
its slot, so it keeps its index while its screen holds the slot), whose
luminance the screens' emission pass reduces on the GPU (`sdfFaceLight`). It is
culled by the view's mask, each tile's reach test and the glass wave's, and a
static one is traced by the volume for its visibility alone: it bounces nothing,
so its place joins the volume's local key and a face that comes, goes or moves
owes the probes a relight of their bits without starting a lighting epoch. The
options weighed were a second set of probe bits for screens (eight light words a
probe and a slot format twice as wide, for an index space the table already
has room for) and folding a still screen's light into the volume as an emitting
patch (its glow at probe spacing, no response on the receiver, and a relight's
latency every time a screen starts or stops changing). The view masks cover
only the prefix named by `SdfViewLights`. The grid indexes the whole table. A
slot a new screen claims reads the bits the probes measured for its previous
holder until they are relit.

**The cutoff.** A light's range is where its light falls to
`SdfPhotometry.RangeThreshold` of display white at the world's darkest exposure,
so at any brighter exposure most of the range lights nothing a view can show:
in the gallery's hall at noon a 5,000 lm downlight's range ran past 60 m while
its light fell under that share of the view's white within 14 m. A ranged
light's reach therefore fades to zero where it gives a white surface
less than that share of the view's own white, keeping its whole response from
twice the share (`sdfLightCutoffFade`), and a tile leaves out a light whose bound
over its boxes, window and cone included, stays under it (`sdfLightReachesBox`).
The fade keeps the cut continuous, so no tile edge shows; the local adaptation
can lift what it removed in the darkest pixels by at most its own gain. Hall,
noon, Direct3D 12: the walk's visits fell from 7.3 to 3.9 a pixel
(`gpu.lights.visited` on `sdf.world$views`).

**The floor of what a surface already receives.** The view's cutoff is a share
of display white, so in a lit room every face that reaches the cutoff is
walked, though its light is a tiny share of what the surface already receives.
On the 2060 in the gallery root (`worlds/gallery/gallery.puck`), once screens and emitter faces joined the one list,
the walk made about 16 visits a pixel in the hall and toybox, 14 to 16 of them
faces: the gallery's panels (`worlds/standard/panel.puck`: 1.0 by 0.6 m of glass
at 3,000 nits emissive under dark paint) and marquees reach several metres under
the view's cutoff while giving a wall there under a percent of its light. So a
ranged light also fades under `SdfPhotometry.ReceivedShare` of the indirect
light the surface receives (`sdfLightReceivedFloor`, the volume's light under
the view's indirect gains and intensity, before occlusion, which scales the
light's visibility alike), and its cutoff is the greater of the two
(`sdfLightCutoffNits`). A faded light gives a pixel at most that share of its
indirect light, and the fade is continuous in both terms, so no tile edge
shows. A tile bounds every lit pixel's floor from below with the least
luminance of the received cubes of the cells its pixels blend, or of a pixel's
extra (`sdfViewsSlotBounds`). A pixel's
cube read weighs the faces by its normal's squared components, which sum to one,
and its slots by shares that sum to one, so it reads no less than that least.
A cell no probe answers, or a pixel that reads no slot, bounds it at zero, and
the view's cutoff alone holds there. The options weighed were sizing a face's
range at the brighter exposure only (it still keeps every panel across a room
under a dark exposure), and a per-tile floor the pixel reads too (exact but a
step at every tile edge wherever a light lies in its fade band).

**Where a tile is decided.** One workgroup decides a tile's masks: the unsplit
views kernels in their own group and, for a binned view, the filter pass, which
writes them into the tile's words of the shade bins. The binned views kernels
read them there, so they hold no barrier and no tile state and shade any pixel
from its records alone.

Each cluster contains a light at most once. The grid separates globals
from local entries and `sdfLightGridEntryFirstInRow` admits just the first
cell shared by a query and a local light. When both boxes cover the same
cells, the tile visits the entries once and tests reach against each box.
The first row fills spare lanes alongside the global lights when the
directory or light count proves the lists fit. Otherwise the row starts
in a fresh group of lanes to preserve the order at the list limit.
`sdfClusterLightsSort` checks both lists together and publishes a separate
order verdict for each. One search from each entry of the shorter list
then marks both positions of a match. The pool stores lights in three
ascending runs, near only, shared and far only. Each cluster can read its
own contiguous slice.

The filter stores up to eight UNORM16 visibility shares per surrounding
cell. A compact lane walks one cell's sorted slot once. At full rate four
lanes take one pair each. A listed share is already packed. An absent
light takes the cell's measured weight, rounded once. The untiled view's
selection can restart the cursor between directional and ranged lights.

**What enforces it, and where that stops.** A tile can exclude only lights
with zero share in every measured slot. An unanswered receiver disables
this cull. The probe writer marks the least luminous face of the packed
cube and positive measured weight. Two masks in the same word mark
the positions of zero shares and their light IDs modulo the list capacity.
Each tile needs just one face per slot for its floor. If no residue occurs
in every measured slot, the tile has no common zero. Otherwise
`sdfViewsIntersectSlots` takes one slot's candidates with those residues
and checks the full IDs against the other slots' marked positions in
ascending order. A collision can only cost comparisons. An absent ID,
including one past the slot's capacity, keeps the light. The tile folds
votes separately so every wave tests the same candidates.

The guarantee rests on the probes' bits as every other
reader does, so the bits answer geometry alone. A probe's bit for a traced
light says whether a ray from the probe reaches the light's position, at any
distance and whatever the light's power, range or colour, and the volume traces
every traced light, a dark one included (`SdfMeshIrradiance.Relight`,
`sdf-probe-relight-stage.hlsli`): a lamp a schedule switches on, a dimmer
brightens or a rule recolours shows in the next frame, and only its bounce waits
for the relight. The ray is blocked only where it leaves a solid between the
probe and the light, or meets an open sheet
(`SdfMeshIrradianceScene.ReachesLight`, `sdfProbeBlocksLight`): the solid that
holds a light, its lantern or housing, is entered and never left short of the
light, so a light set inside its fixture lights the street as its author meant;
a two-sided test would let the lantern hide it from every probe. A static fixture has no authored
way to opt out of the volume's occlusion
([open item](../plans/open-items.md#lighting-and-gi)).

**What it costs and saves.** A tile with no candidate skips the intersection.
In the hall the walk's
visits fall to the lights that are seen: at the lift lobby on Direct3D 12 at
1280 by 900, 5.4 million visits a frame over 1.15 million pixels where reach
alone keeps 18.3 million. A visit costs the same whichever kernel makes it, so
the views pass's time follows the visits it no longer makes.

## A creation's occlusion is an analytic solid culled as a light is

**The problem.** The screen-space ambient occlusion sees only what the camera
sees within its radius: a character standing at the screen's edge, or wider than
0.75 m, leaves the floor about it lit as open ground. The irradiance volume's
probes are metres apart and trace no moving body. And a point light, a tube, a
screen or an emitter face has no shadow but those probes: a body under a lamp
casts nothing on the floor.

**What was weighed.**

| Option | What it would give | Decision |
|---|---|---|
| An analytic solid per creation (Quilez's sphere, capsule and box occlusion and soft shadows), culled per view and tile as lights are | Contact shade and soft shadows from what stands anywhere about a surface, at a few solids a tile | Built |
| A shadow map or cube map per ranged light | Exact shadows of every caster | Not built here: memory and redraws per fixture, as the light-walk decision weighed ([above](#a-pixel-walks-the-lights-that-reach-it-and-that-its-probes-see)) |
| A wider screen-space radius | More contact shade on screen | Not built: it still misses what is off screen, and costs every pixel |
| Solids taken from each mesh draw's box on the GPU | Per-part solids that ride the draws' slots with no host work | Not built yet: a draw carries no author's opt-in, a bake group's box is no fit for a part, and a view's mask holds 128 records, not a world's draws |
| Occluders as records of the lights table | No new table | Not built: the lights table's 128 records are the lights', which the validator holds a world to, and an occluder is visited by every ranged light rather than walked as one |

**The rule.** An occluder's ambient term adds nothing at and past its `Reach`
from its centre: it is scaled by the window a point light's falloff takes, which
is exactly zero there. Its shadow toward a light reaches as far as the light
does, as a real shadow does: a lamp high to one side throws a body's shadow
metres past the body, which a window about the body would cut short. The
shadow is exactly zero wherever the segment from a point to the light passes the
occluder's bounding sphere by the penumbra's half width or more, so it adds
nothing outside the hull of the light and that sphere grown by the penumbra. On
those two rules the view's mask, each views tile's mask and a glass wave's mask
leave out the occluders that can reach nothing they shade, by the same machinery
and the same two boxes the lights are culled by (`SdfLightSelection.SelectOccluders`,
`sdfOccluderReachesWalk` in `sdfViewsTileLights` and `sdfWaveLightMasks`): one
mechanism, a third mask beside the lights' and screens', which a tile decides
once its lights and screens stand. The view's mask on the host weighs the
shadows toward its point, spot and line lights; a screen's or an emitter face's
shadow from an occluder whose reach the view does not see is left out there. An occluder takes from the ambient, indirect and reflected environment
terms and from a ranged light's, screen's or emitter face's visibility; it never
takes from a directional light, whose cascades are its shadow, nor from the
lights' screen-space contact term.

**What it reads.** Presentation float only: the occluders table the frame
carries (`SdfFrame.Occluders`), posed on the host from the anchors the frame
draws its placements and bodies at (`WorldCreationOccluders`,
`WorldAnchorPoses`). It reads no field and feeds nothing back.

**Which solid.** A body casts its kit's collider where that is one sphere,
capsule or box (`WorldCreationOccluders.BodyLocalOf`, from the compiled
collider `IWorldStampSource.Collider` gives): the volume the kit is authored to
fill, and the one the body collides as. A placement, and a body whose kit has
no such collider, fits a solid to the box the creation's shapes fill at rest
(`WorldCreationOccluders.LocalOf`). That box counts a shape no box holds (a
flared, twisted, elongated or swept one) by its cull sphere, which for a
character stands far wider than the body. The default character's mech suit
has a rest box of about 2 m by 2.4 m by 1.6 m that reaches 0.37 m under its
feet, because its flared shins and shoulder pods count by cull spheres up to
0.8 m in radius; the capsule fitted to it is 0.9 m in radius, sunk into the
floor, against the suit's 0.35 m kit capsule, and it takes most of the sky from
the floor and furniture a metre and more about the body.

**What enforces it, and where that stops.** `sdfOccludersAmbient` and
`sdfOccludersShadow` are the only readers of an occluder: the first multiplies by
`sdfOccluderWindow`, and the second answers one wherever the segment passes the
solid by the penumbra, which `sdfOccluderShadowsBox` bounds, so an occluder a
tile or a wave culls changes no pixel there. Records multiply, so
each body and placement casts one record a frame (`WorldCreationOccluders.AppendTo`
rebuilds its candidates from empty), and `world.occluders` lists what was packed
and who cast it. A body's own
surfaces skip its occluder by the frame slots its record names, which only a
body's stamp provides; a static creation's sphere or capsule darkens the faces of
its own it holds. One solid stands for a whole creation at rest: a creation
whose rest box holds far more than its body (a lounge's rug, a stool before a
cabinet, a shape counted by its cull sphere) casts as its box, and a part that
swings away from the rest pose leaves its solid behind.

**What it costs.** A view with no occluder in its mask reads no record and runs
no loop. A pixel pays a sphere or capsule test for each occluder its tile keeps
in the ambient term, and one more for each ranged light it shades; a box costs
three faces of Lambert's formula and a ten-step search per light. The frame's
occluders are posed on the host each frame, one anchor each, and the views stand
while the occluders their masks keep stand.

## A diagnostic view never covers its evidence

A debug view that flags a suspect value never draws over the pixels it flags
(the owner's ruling). Flagged pixels stay identical to `world.debug-view off`:
diagnostic views keep temporal resolve, sky, glass, fog and exposure, and their
marks are composed after resolve or in the 2D overlay, never into temporal
history or lighting.

The untouched frame is the default. Marks sit outside the evidence:
- a pin per cause, beside the item, at most 16 on screen;
- contours outside a flagged region, with an untouched gap;
- for physics, the contradicting geometry drawn in the empty space around the
  drawn surface (a collider's corners, a support caliper).

Muting the unflagged context is an optional mode, because dimming changes the
perceived brightness that exposure and lighting checks depend on.

A red flag is a named contract violated on matching state, with a witness
outside an error budget built from the system's own precision. Amber is a
suspicion and is off by default. Unknown means not evaluated, so an incomplete
scan never reads as clean. There are no allowlists or recorded baselines: a
misfiring check is made precise, or the data is fixed.

A mesh comparison certifies surface correspondence before it can be red. A
normal ray that misses a nearby edge and reaches a distant surface proves no
local discrepancy. Diagnostics search the retained mesh hierarchy for the
nearest triangle point within a precision-derived neighbourhood, including
edges, vertices and zero-distance contact. The search radius bounds coverage,
never the error budget: the returned triangle supplies its own bake precision.
No local match means unknown, never clean or red. Collider boundary separation
is the unsigned Euclidean distance; a nearest point alone does not certify
which side of a closed solid contains the witness. Reports distinguish sampled
red, clean and unknown outcomes from clustered finding counts.

Every view has a console companion, `world.debug-view report`, which runs with
the view off and headless. Each finding carries its identity, the predicate and
its witness, coverage, lifetime and provenance back to the `.puck` source. Pins
are addressable by `world.view.pick` and `goto`, which moves only the camera.
A capture with a view on saves the untouched frame, the annotated frame and the
report from one frame.

## Lights, screens and the camera are photometric

**Every light, screen and emissive surface is authored in real units, and the
frame shades in luminance (the owner's request).** A directional light's
illuminance is in lux (a clear midday sun about 100,000), a point or spot
light's luminous intensity in candela or its luminous power in lumens (a 60 W
bulb about 800), with a colour or a colour temperature in kelvin; an emissive
surface's, a sky layer's and a display's luminance is in nits (a CRT about 150).
A light's colour is scaled to unit luminance, so it gives exactly its quantity.
The frame's radiometric unit is the nit: a light record carries its illuminance
(or intensity) over π, so a Lambertian albedo ρ under an illuminance E shows
ρE/π, the irradiance volume traces and stores nits, and a light's specular lobe
scales by its illuminance. `SdfPhotometry` owns the conversions, and the `.puck`
language takes `lx`, `lm`, `cd`, `nit` and `K` on the fields that carry them.
The sky is consistent with the sun because its colours are in units of a layer
luminance whose default is a clear day's sky (10,000 nits) beside the default
100,000-lux sun, so the sky lights the ground about a fifth as brightly as the
sun does.

**A camera exposure maps the luminance to the display, before the tone curve and the encode.**
`render.exposure` is manual (an `EV100`) or automatic. Exposed light of one is SDR
white, so at an exposure that maps a white surface's light to one, an 18% grey card
encodes to the sRGB code 118.

**An automatic exposure meters the view's own image.** Each view's composite
bins every output pixel's luminance, at the view's whole exposure, into a log
histogram (`SdfExposure.MeterBins` bins over `SdfExposure.MeterStops` stops
from `SdfExposure.MeterLowestStop` below display white), weighting each pixel
toward the centre by `render.exposure.center`. The recorder reads the
histogram back once the frame's slot completes (`SdfSkyRecorder`,
`SdfViewExposures.Publish`), and `SdfExposure.Meter` averages its bins
between the `low` and `high` percentiles into a scene luminance, which aims
the exposure less compensation within the bounds. The exposure holds while
the reading stays within `render.exposure.band` stops of the one it settled
on; a reading past the band starts it following the meter, easing over the
adaptation time until it settles again, so a walk through an evenly lit room
does not move it and walking into a dark room or out under the sky does. A
camera cut holds the exposure until a destination reading lands, then adapts
at the authored rate. When the destination's camera lighting arrives, its
first image replaces the fallback target even inside the dead band.
The same adaptation time brings in the camera's measured sky share and
six directions of incoming light when a destination sample arrives late.
The meter reads what the view shows: dynamic meshes,
anchored lights, screens, emissive fittings and the sky. Each view meters
its own image, a window's or a sky layer's view included, and a portal's
picture enters its viewer's image at the brightness the window shares give
it, so nested views compose with no special case. The neutral engine default
averages the whole picture alike with no band (`SdfExposure.Default`); the
debug world's basis authors its band, percentiles and centre weight.

**How night reads is the author's (the owner's ruling).** Night exposure is
the lead's call for the debug world, provided authors can style it as their
vision demands: the exposure's floor and curve stay authored data, keyable on
the day clock, and the engine fixes no night look. The debug world authors a
readable deep-blue night.

The readback rather than a GPU-resident exposure was chosen because the
exposure is read on the host in the same frame by every consumer that divides
by it (display-referred terms in views and glass, the window shares, the
curvature strength, the point lights' ranges, `world.exposure`): one value
owned in C#, a few frames late, against a time constant of most of a second.
Its cost is that a cut shows the previous exposure for those frames. A
rejected alternative was keeping the irradiance probes about the camera as the
meter: they measured light arriving at the camera position, which stepped by
two stops between neighbouring lattice cells along an evenly lit hall, and
could not see dynamic meshes or anchored lights. A
Puck-native option is still open for the owner: exposure authored per place
or world and blended across seams, so a world's author sets each room's key
directly instead of a meter inferring it.

The view's camera sample of the volume (`SdfMeshIrradiance.TrySampleCamera`)
is no meter: it gives the air about the camera its open sky (`airLight`) and
lights a surface no probe answers. Until a sample of the view's current shot is
known the air takes no sky: the noon sky scattered by even thin haze outshines a
closed hall's lit walls, so assuming it open washes the hall out, while taking none
only leaves distant terrain unhazed for the frames the sample takes, and the
sample's light holds across a cut as the exposure does. When no visible lattice probe answers, the
tracer measures radiance at the camera itself, which measures an enclosure
smaller than a lattice cell without importing light from another room. A
missing reading holds the previous exposure; the authored EV initializes a
view before its first reading. `world.exposure` names each view's meter
reading, its target, whether the band holds or follows, and its camera
sample's source. The eye adapts across a scene
where a camera cannot, so an automatic exposure also adapts locally by an
authored share (`render.exposure.local`): the views stage moves each surface's
exposure from the view's toward the one its own illumination (the lights'
diffuse terms and the volume's indirect light, against the image meter's
reading taken as a scene of 0.4 albedo) would meter, within six stops; the
reference is the meter's held and eased reading, so it moves only when the
exposure does. The view meters the adapted image, whose reading follows that
reference by the local share of its covered weight (the composite sums the
coverage beside the bins); `SdfExposure.Settled` solves each reading for the
reference that reads itself, so the band holds as wide as authored instead of
widening by 1 / (1 − local) and holding wherever the meter arrived from. So a room beside its sunlit windows reads as a
room and the sunlit ground through the window as ground, while a dark paint
under the same light stays dark; the composite scales the sky share so the
sky's brightest texel reaches display white rather than clipping, and a window
from a dim room shows the sky's gradient. The gain reads illumination, never a
surface's own luminance, so no dark albedo is lifted by it, and the volume's share of that illumination is smooth over a cell, so the
adaptation carries no halo across a depth edge and agrees between views of one
world.
Each view's composite multiplies its output by its exposure, so a dark lobby
lit by its screens and a sunlit garden both read. A window onto another world
and a sky layer's view carry the world beyond at an exposure between its own
and the viewer's: the view beyond the glass applies its exposure to the window
share (`SdfViewSnapshot.WindowAdaptation`, authored on `screens[].source.windowAdaptation`, neutral 0, standard 0.75) and the view looking
through applies the rest of its own, so the window shows
`L · E_viewer · (E_window / E_viewer)^share`, a sunlit garden seen from a dim
room reading as a garden rather than white, and a night field seen from a lit
room as night rather than black; every level of windows within windows carries
the same share, so the result is the same whatever the nesting. A display shows
its picture, decoded from its working image, at its peak luminance; terms that are display-referred by design
(a seat's preview tint, an unbound screen's glass) are divided by the exposure;
the editor grid is drawn by the composite over the exposed picture. The
stylized curvature terms (the ridge light, the cavity and the ink line) apply
to the exposed colour at the strength of the surface's own exposed
illumination against the white the meter aims for (`SdfExposure.ReferenceWhiteOf`),
so a lit room keeps its crisp edges and a dark room's edges stay as dark as its
walls rather than drawing light lines across them. Exposure is presentation only: it reads presentation time and the
rendered image, and nothing in simulation state depends on it.

**A point or spot light ends at a range derived from its intensity.** Its falloff is the windowed inverse square
`saturate(1 − (d/r)⁴)² / d²`, smooth and exactly zero at the range `r`, the
distance at which a white surface facing the light shows 1/256 of display white
at the darkest exposure the world adapts to. Past it the light darkens nothing a
view would show, and a view whose frustum misses its sphere skips it, which
lifts the old eight-light cap: a world's lights table holds 128, and each view's
pass block carries a mask of the ones it shades.

**A fixture that stands still is occluded and bounced by the irradiance
volume.** The frame has no shadow path for a positional light (the cascades are
the sun's), so a static point or spot light (one with no anchor,
`SdfLight.IsTraced`) is traced where the bounce already is: each probe records
which such lights its centre sees, one bit a table record, and lights its hits
by them under a traced shadow ray, so their light bounces about their room; the
views pass takes a light's visibility at a surface as the share of the probes
about it that see it, so a downlight lights nothing through the slab under it,
and a room's own fixtures light it indirectly. The occlusion has the volume's
resolution, so the wall, slab and doorway are what it resolves and a plinth's
shadow is the ambient occlusion's. An anchored light moves with its anchor,
which the volume cannot follow, so it lights through every wall and bounces
nothing.

**A matte surface reflects little of the sky.** The specular lobe's reflection
of the environment is its directional albedo, the split-sum environment BRDF
(`sdfMaterialEnvironmentBrdf`) over the environment blurred toward its
irradiance as the roughness widens the lobe, and a material with no specular
response reflects none of it; a Fresnel edge at grazing that ignored the
lobe's width made painted stairs and placards read as chrome.

**Considered, and set aside.** Scene-referred values left as stylized weights
with a global gain, since no gain makes a 150-nit screen and a 100,000-lux sun
read in one frame; a cutoff radius authored per light, which would make the
range a look decision for every light rather than one derived threshold; a
cube or dual-paraboloid shadow map per positional light, six raster passes of
the world a light a frame
where the hall holds 68 of them, for a sharper shadow than the rooms need; and
a window published unexposed for the viewer to expose, under which a sunlit
world seen from a dim room blows to white.

## The pipeline foundation

**Fixtures before features.** The first bounded deliverable is repeatable
pipeline verification and per-pass work counters, then shared opaque visibility with
one procedural mesh and one SDF wall. An importer, a material editor, and
skeletal animation do not precede that proof, and no package introduces an
alternate compiler, World driver, or verification script.

**A fixture's oracle is independent.** Expected pixels are derived
arithmetically or asserted by region and object, never taken from a captured
baseline or from two backends agreeing, because two backends can agree on the
same wrong image. Frame counts derive from pinned logical steps and reset
semantics, not the scheduler's cadence. Float presentation pixels are never
claimed as simulation-state determinism.

**Performance is judged by the worst frame, with counted work beside it.**
Quiet-machine timing reads the frame-rate bar; code, disassembly and live work
counts explain where its cost comes from and what a change moves. Read
`host.frames` and `world.gpu-timing` with no build, test or other GPU work
beside the debug world. Counts are diagnostic evidence, never a substitute
for that timing. Dynamic resolution's load signal and the editor's per-pass
readout ([editor](../plans/editor.md)) are its
runtime readers. Work counts extend one shared read
contract: a completed sample carries identity, labels, pass states, and counts
together, there is no parallel pipeline-only counting interface, and no label
is borrowed from the currently installed graph.

**The frame-rate bar is the slowest frame at the highest quality.** Until
initial development is done, every machine runs the highest quality settings,
and lower qualities wait (the owner's ruling). Those settings are the
`world.quality high` preset: high shadows from two shadowed lights, ambient
occlusion, temporal reconstruction, high indirect lighting and native render
scale. The bars, each the slowest frame and not the average:

- the RTX 2060, the lowest-powered desktop the programme targets: a steady
  60 FPS, every frame under 16.7 ms;
- the RTX 4070: a rock-steady 60 FPS (the owner's ruling);
- the Steam Deck: a rock-steady 45 FPS minimum, every frame under 22.2 ms (the
  owner's ruling).

Each machine still meets its bar with its own strengths
([each machine runs to its own
strengths](engine-design.md#each-machine-runs-to-its-own-strengths)), never by
dropping below the highest quality. An average hides the
hitch a player feels, so a periodic stall (a camera enumeration, a live
mutation's apply, a pipeline compile) misses the bar even when the mean is
fast. A lower tier, a coarser shadow snap or reduced contact detail is never
the fix for a missed bar, and neither is latency that hides a slow frame
(generated frames, a deeper GPU queue). Pipelining the simulation beside the
frame is a different thing and is allowed (the lead's decision, delegated by
the owner): engines commonly run their game thread a frame ahead of rendering,
and a fixed tick rendered by interpolation already sits up to a tick behind.
The frame presents the latest completed tick, look, camera and cursor read
input at present time so the view answers the hand at once, and the time from
input to display is measured on the benchmark route and kept within a budget
the design states. Counted work explains a change;
the bar itself is read by timing the worst frame on a quiet machine.

**A frame is pipelined across frames only once its camera is latched.**
Capturing frame N+1 while frame N's recordings run moves N's presentation into
the next host iteration, so world state reaches the display two frames after
it is captured, which the paragraph above allows, and so would look, which it
does not. The latency once the pipeline is built is one frame from look input
to display and two from world state. Look is not read at present time today:
the seat steps its live look once a fixed tick and presents it at the frame's
interpolation fraction, where the body it frames is drawn
(`WorldSeatViewState.PresentedLook`). Keeping a pipelined frame one frame from
look therefore takes a latch: just before frame N's recordings open, the
seat's camera is evaluated again from the newer look sample against the inputs
frame N's capture gave the evaluator, which is a pure function of them
(`SdfCameraProgramEvaluator`), while the stateful parts (the chase boom's ease
in `WorldSeatViewState`, the clearance) carry frame N's results rather than
stepping again. Until that latch exists the pipeline is not built, since
without it look would gain a frame; the frame's own chain is shortened inside
its interval instead ([the CPU frame](../plans/open-items.md#the-cpu-frame)).

**A frame costs what changed and what the display shows.** The bars are met
by the frame's architecture, never by a lower quality, so the architecture
has to make each kind of work follow its own rate of change. Four rules do,
ordered across [the engine job system](../plans/engine-job-system.md) and
[the GPU frame's budget](../plans/frame-budget.md#the-frames-architecture-what-is-left):

- The scene is resident on the device and changes by deltas. A transform slot
  has one writer, chosen when its creation is registered: the host for a
  still or simulated slot, and for authored presentation motion a kernel that
  runs the compiled motion program on the device. The program stays authored
  Puck; the kernel is machinery, as the shading interpreter is
  ([authored shading](#authored-shading)). Rejected: a hand-written kernel per
  kind of motion (grass, banners), which is a feature in engine code.
- A raster pass's commands are its draws: the selection kernel compacts its
  survivors in slot order (built, `SdfMeshOcclusion`).
- A pixel pays for what changed in it. Work kept by pixel or by tile is held
  while the receiver it was built for stands there, and a kernel saves time
  by wave and never by lane, so whatever decides to hold is uniform over a
  group. Such holding lowers the standing frame alone: when the camera moves
  every pixel holds another receiver. The frame in motion is lowered by each
  pass doing less for a pixel and by records kept in world space. The first
  rule built is the temporal resolve's: a complete window keeps its mean and
  replaces one phase's term in it, with a full sum once a period for each
  group of pixels. Rejected: holding a window only while its replaced phase
  is bit-equal, which light that turns with the day almost never allows; and
  a turn to sum in full chosen by pixel, which puts a summing lane in nearly
  every wave.
- The device's caches of derived products are never state. Compiled
  pipelines, like meshes and compiles, live in the device cache root
  (`WorldCacheRoots`), keyed by their inputs, so a boot with a new state
  directory still starts warm.

**Worlds are mostly static, and sculpting happens in the editor.** Most of a
world's geometry never changes while it is played, and editor mode is where a
creation's field is sculpted. The cost of evaluating an authored field therefore
belongs to the moment it changes, not to every frame: a played world renders a
representation baked from its static geometry, which can ship with the compiled
world as an optional cache, and a sculpt edit rebakes only what it touches.
The field interpreter serves the bake and CPU queries; the frame draws meshes
already available while replacement geometry bakes. Dynamic bodies bake per
rigid part, since their parts move without changing shape.

**Counted work is diagnostic evidence.** Read dispatches, vertices, texels,
uploaded bytes and bake evaluations beside quiet-machine worst-frame timing
on the debug world at `high`. Nothing records those counts in the repository,
and no floor-tier ledger or march-step gate exists. A count identifies work
to remove at its cause; it never grants a frame over the machine's bar.

**Attachment ownership belongs to the pipeline plan.** A backend executes a
plan it does not own. Outputs are versioned, each version has one writer, and
forwarding transfers ownership rather than permitting multiple writers; a
`load` flag alone cannot express a depth prepass followed by an update.

**The first hybrid resolve uses the full valid per-view extent** and keeps
SDF culling for traversal only; a coverage-union optimization follows
correctness and measurement. A shared image is an agreement about extent,
format, color space, sampling, and lifetime; an opaque surface adds a shared
camera, depth, coverage, material interpretation, and coordinate conventions;
lighting or volume adds a composition contract; an authoritative field is
separately admitted deterministic data. An arbitrary image shader has no
meaningful depth, and compilation does not turn it into a surface or a
simulation.

**The persistence boundary is a per-instance override committed through a
document mutation.** An override is authored state like any other; session
state (pause, steps, preview time, captures, feedback history) stays out; time
scale is document data; shared files keep their defaults; headless validation
needs neither a GPU nor a local compilation.

**Distribution is a source closure plus a manifest** of logical paths, content
hashes, compiler, options, and adapter identity, and required capabilities,
with each pass's precompiled binaries per backend and variant versioned by its
interface hash, so loading a package needs no compiler. Packaging is not a
sandbox for arbitrary GPU code, and the trust boundary says so.

**Replacement memory has separate steady-state and replacement-peak limits**,
checked before candidate allocation, counting still-live old and retired
allocations; the installed graph is never released to satisfy admission. The
numerical release limits are the owner's decision.

**The release profile is the packaged candidate that ships the official
world**, the same candidate every other programme's release evidence names;
a threshold is either a device's authored memory bar or measured against that
candidate, never inferred from one run. The
foundation releases independently of hybrid work when its gates pass.

**The official world is the live qualification world.** `worlds/official` shows
the features composing on both backends while the canaries under
`experimental/tests/Puck.World.Canaries` are quarantined. A workload names the
world it actually boots, and its observations establish only that world's
behaviour under the exercised conditions.

**Hardware- and environment-only checks run once, at the programme's close.**
A check that needs a particular device, driver state, operating system or
display is not run package by package. Each is listed in
[the programme's deferred checks](../plans/rendering.md#deferred-to-the-end),
and they run together when the programme ends, on the code it finally ships.
For the GPU checks each change runs, whether the two backends agree is judged
in one final review pass rather than change by change.

**Device-local memory is counted by role, not by memory type.** Images,
device-local buffers and imports count on both backends; host-visible,
staging, upload and readback memory never count. On a unified-memory device
every memory type can be device-local, so a memory-type test would count
staging and readback buffers there and not on a discrete card, and a
`peakDeviceLocalBytes` threshold would mean something different on a handheld
than on a desktop. Counting by memory type is therefore rejected, on
unified-memory devices included.

**Representations are chosen by measured cost**, never by replacing
"everything is an SDF" with "all environments are SDFs"; meshes, continuous
fields, and baked distant content may each fit a scene, and no broad shadow or
ambient-occlusion speedup is assumed without a scene and fidelity comparison.

**The in-process authority steps on its own thread (`WorldStepThread`) while the
frame thread presents the last collected tick.** `HostLoop` produces frames
beside an in-flight tick outside lockstep, and `Puck.World.Presentation` has no
compile-time reference to `Puck.World.Server`, reading only published tick
snapshots and deliveries collected at `WorldLinkBoundary`. Background authoring
reclaims (`MemoryAccount.ReclaimForAuthoring`) run as background collections so
play never blocks for authoring.

## How worlds reach the GPU

**A world is runtime data, so no shader binary depends on a world.** A world is
authored as a document, loaded while the game runs, and visited through a
portal, and a device receives binaries and data rather than a toolchain. A
binary therefore depends on its source and its declared interface and on nothing
else, and a GPU layout is never derived from a world's rows: a layout a world
could change is a binary a world could invalidate. A shader-owned layout
recovered by reflection is rejected because two backends have two packing rules,
members match by convention, and nothing is shared between passes. A world-owned
layout with a header generated per world is rejected because it forces a shader
build per world, which is what a runtime-loaded world may not require. A
KERNEL-class probe kind's kernel therefore compiles at build, as do the camera
frame converter's kernels and the display encode every swapchain compositor draws, and a pipeline
package loads from its binaries.

The rule is about interfaces and layouts, and [authored shading](#authored-shading)
stays inside it. An authored `shade` program is runtime data too: its op stream
and parameters are words in the appearance tables, read through the same
engine-declared interface by a fixed interpreter kernel, so a world with
programs needs no compile to draw correctly. A kernel specialized to a set of
programs is an optional derived product keyed by its inputs, compiled in the
background or prewarmed by `world prepare`; a device with no compiler or a
cache miss interprets, and no layout, binding or interface ever differs by
world. A world-derived layout stays rejected.

**A world names its pipelines by source, and its package's compile stores their
packages by key.** `puck compile --tree` packages every source a package's
pipeline row names into a package store beside the package's root document
(`packages/`), each under a key over the
source's closure, its passes' interfaces, and the names it plans under. A row
naming a source loads the stored package with that key and compiles nothing;
only a source with no stored package compiles, through `ShaderPipelineLoader`,
which is the authoring path, and where nothing can compile it the row is refused
by name. The compile does not rewrite a document's rows to name
packages. The document an author edits is then the document that ships, a
compiled package booted from its output finds its packages beside the document,
a source boot compiles on first use, and an edited source misses its package
and compiles, so authoring keeps its loop without a second document.

**A pass declares an interface, and its declarations are generated from it.** A
pass names the scalars, vectors, arrays, and images it reads and writes, each
with a name and a GPU type, the way a function declares a signature. A shader
package is the unit that ships: the sources, the interface, the declarations
generated from the interface, and the precompiled binaries for each backend and
each quality variant, versioned by a hash of the interface. Generated
declarations carry explicit offsets and explicit binding slots, so the layout is
identical on every backend and no backend's packing rules are consulted; scalars
generate a named struct, so a GPU debugger shows members rather than bytes, and
arrays generate accessors that hide the element format. A world binds a row to
an interface member with data — `parameter water.tide = state.cisternLevel` —
and the shader cannot tell a literal from a bound row. A compiled world records
the interface hash it was validated against, and a mismatch refuses at load
naming the package. The pass chooses an array's element format, and the bound
row has to be able to fill it, so validation refuses a row whose kind or bounds
do not fit, naming the row and the member; the conversion runs once per tick on
the CPU.

**One binding contract serves every pass kind, grouped by how often the bound
data changes.**

| Group | Changes | Holds |
|---|---|---|
| Frame | every frame | resolution, presentation time, the deterministic tick, the pointer |
| World | every tick at most | the state mirror's regions, the field lattices |
| Pipeline instance | on install or resize | pass parameter blocks, persistent and history resources |
| Pass | every pass | transient inputs and outputs |

Each group is one descriptor set on Vulkan and one root-signature table on
Direct3D 12, plus a sampler table when the group holds a sampler, because a
Direct3D 12 descriptor table cannot mix samplers with other views. The group's
ordinal is its set and its register space on both backends. The binding kinds are closed and the same for every pass kind:
constant buffer, read-only buffer, read-write buffer, sampled image, storage
image, and sampler. Push constants carry at most an
index, so nothing authored or bound lives there and the portable push-constant
minimum stops being a design limit. Widening the current fullscreen contract by
one binding kind is rejected because it deepens the split between two unrelated
binding models; raising the push-constant block per adapter is rejected because
a layout that differs per adapter forks the interface and takes the
cross-backend pixel verdict with it. A pass's resource needs come from its
declared interface, so the frame graph's planner and the binding contract read
one statement.

**The closed set of binding kinds is one type, `GpuBindingKind`.** The pass
interface, both backends' layout planners, and `IGpuBindings.WriteBuffer` all
read it, and whether a buffer is read or written is part of its kind, so it is
the one statement of buffer access. Keeping another binding-kind type beside it
with translations between them is rejected, because each translation is a
second statement of the same access that can drift from the first. A
positional compute binding (`GpuComputeBinding`) states it too, and holds only
buffers and storage images: a sampled image is always read through a separate
sampler in a group, so no combined image sampler exists anywhere.

**A binding is visible to the pipeline's stages, never to its own.** A
pipeline's stages come from its pass kind, compute or vertex and fragment, and
every binding and the pushed index are visible to all of them. Direct3D 12
therefore gives each root parameter `ALL`, or the one stage of a single-stage
graphics pipeline, and Vulkan gives each binding and the push range the
pipeline's stage flags. Reflecting each stage's bytecode to narrow every
binding to the stages that read it was rejected: Direct3D 12 sets visibility
per root parameter, so a table holding a vertex-only and a fragment-only
binding would need `ALL` anyway or a split into one table per stage, which
breaks one view table and one sampler table per group and moves the root
indices. Narrowing returns only if a measured driver cost shows it pays.

**A device's descriptor heaps are the device's own size, and a candidate is
admitted into them or refused.** Direct3D 12 binds one shader-visible view heap
and one sampler heap per device, and every descriptor pool is a range of them.
The view heap takes the size the device reports,
`GpuDeviceCapabilities.ViewHeapSize`, and the sampler heap takes the smaller of
the reported `SamplerHeapSize` and `StaticSamplerHeapSize`, since root
signatures with static samplers are bound beside it. A runtime that does not
answer options 19 reports the sizes every binding tier guarantees, 1,000,000
views and 2,048 samplers for both sampler limits. The
heaps are created once with the device, and the device outlives every world it
presents, so no world's demand sizes them. What varies is admission. Each pool
owner states its pools' sizes statically, and its own pool creation reads the
same statement, so `GpuDescriptorHeapBudget.TryAdmit` checks a candidate's
demand against the free ranges before anything is allocated. A candidate that
does not fit is refused by name when it would install, as a pipeline over its
memory budget is refused with `SHADERPIPE_BUDGET`; the installed graph keeps
presenting and nothing grows. A heap's bytes are its size times the device's
descriptor increment, counted under `memory.directx`. At most
`GpuDescriptorHeapBudget.MaxLivePools` pools, 1,024, are live on one device,
which bounds the range allocator's bookkeeping; a pool past it is refused by
name, as a pipeline past `ShaderPipelineLimits.MaxPasses` is.

Two ways of sizing the heaps were rejected. A cap stated in a document has no
basis, because nothing an author writes knows how many pipelines, views and
previews a session will install, and a cap below the device's limit refuses work
the device could hold. Sizing the heaps from the first world's summed demand,
doubled so a reload can hold both graphs, ties the device's heaps to whichever
world booted first, so a larger world loaded later on the same device is
refused although the device has room.

**HLSL compiled by the pinned DXC is the one source language, and a generated
echo pass is what proves the layout.** One language, one compiler, one cache
key. A second language would need its own front end, a translation back into
HLSL for DXIL, a register remap between the two, and offset reconciliation
wherever their packing rules disagree, and none of that buys a pass anything,
so every pipeline source is HLSL. Because declarations are generated, the engine assigns every group,
binding, register, and offset itself, which is what a language-level parameter
block would otherwise buy and is a stronger cross-backend guarantee than any
allocator's. Slang is the better language and the wrong trade: DXIL still
comes out of DXC, so a Slang pipeline pins two toolchains; it compiles several
times slower on the largest include, which is already the slowest part of the
build; and the features that would justify it, precompiled modules and link-time
specialisation, are not yet stable. Revisit it when a precompiled-module path is
stable, when DXC stops being maintained, or when a generated declaration cannot
express a group identically on both backends. The contract is indifferent to the
language, so a revisit touches no world and no interface — an interface can
generate a module as easily as an include. What a single reflecting compiler
would have given is proof that both backends agree on the generated layout, and
that proof is taken by running instead: every package build generates an echo
pass per interface that reads each member through the generated declarations and
writes it to an output buffer, the members are filled with distinct sentinels,
and the read-back has to match exactly on both backends, so a layout the
generator got wrong fails the package on a real driver before a world binds to
it. Compiler reflection over both binaries is a second, cheaper build-time check
for hosts with no GPU.

**The SDF VM holds the GPU interpreters.** A world's signed-distance program runs
in `Puck.SdfVm`'s kernels, as does a material's authored shading program
([authored shading](#authored-shading)), admitted under the rule this entry
ends with: its consumer is the views and glass passes, and one op table
generates both of its tiers. Any other GPU effect is a pipeline pass compiled
from HLSL. A second, general-purpose bytecode interpreter, the removed
the shader VM project, is rejected. It had no consumer but its own tests, no kernel
included its GPU half, and nothing compared its host and GPU interpreters. It
therefore added a C#/HLSL contract that no check held and a second copy of the
PCG3D hash. It also duplicated work each existing path already owns: an authored
effect that is not a signed-distance field is better expressed as a pass with a
declared interface than as a program interpreted per pixel. A future interpreter
is admitted only with a consumer on the render path and a check that holds its
two halves together.

**Presentation samples a state mirror at presentation time.** The compiler knows
statically which rows a presentation binding reads — HUD, camera, pipeline,
material, signed-distance program — and that deduplicated union is the
presentation manifest. Each client view holds a mirror compiled from it: a flat
table of slots carrying a row ordinal, a key, a target flag, and a conversion,
resolved to ordinals when the document is installed, so no string, dictionary,
or reflection sits on a per-tick or per-frame path and nothing allocates after
warm-up. The mirror refreshes at the settled tick boundary from the rows that
moved plus the slots still in motion, because a row version says when a stored
value changed and not when a read changes: an easing follower keeps chasing
after the write that kicked it, and an advancing or cycling cell moves with its
clock, so those slots refresh each tick until they rest. A moving slot keeps two
samples, the previous tick's and the current one's. Presentation time is the
tick plus the frame's interpolation fraction, and a cell carrying a
value-over-time trait is evaluated at that fractional time, so a parameter eased
by a 30 Hz simulation is smooth at 144 Hz. A plain cell steps, because a score
of 3.5 is wrong and an author who wants smoothness declares `dynamics`. An
offscreen capture pins the fraction to one, so a capture shows exactly one named
tick. Presentation time is a float and never re-enters state. On the GPU a
bound scalar is copied into its pass's parameter block at the offset the
interface fixes, and a bound row fills an array member in that pass's own World
group block; each is written only when its value moves. Arrays live in shared
regions keyed by row and element format, so two passes reading one row the same
way read one copy; a row bound once is indexed per instance, so a board of
sixty-four pieces is one binding. Shade fields read named lattice cells directly
from the presentation view. The view applies delivered cell writes in place, and
each residency follows their change journal to update its sampled table. The
mirror reads through [the presentation view's state interface](runtime-and-delivery.md#the-presentation-view).

**A binding reads eased by default and the stored truth with `.$target`, for
every consumer.** A HUD gauge, a camera operand, and a pipeline parameter answer
one question, so they share one rule: the parsed binding carries its target
flag into its mirror slot, so no consumer can read truth where the token asked
for the eased value. Giving pipelines their own default is rejected
because it leaves two mechanisms for one decision. Changing the default later
moves camera and pipeline pixels and the parity contract, and moves no state
hash, because easing is presentation-side over the exported rows.

**A member is bound or overridden, never both.** A `views.graphs` row's
`parameters` bind a pass's config field to a literal or a state token, and its
`overrides` set the field's authored value, which a live `pipeline.set`
previews and `pipeline.commit` records. A row naming one field of one pass in
both is refused at validation, naming the row, the pass and the field. Letting
one win silently was rejected: an override that a binding overwrites every
frame is a commit that changes nothing on screen, and a binding an override
masks is state that never reaches the pass, and neither shows the author why.
An unbound field keeps the value its source's default and the row's override
give it; a bound field's fallback is its source's default, which it draws while
its binding does not resolve. A live `pipeline.set` of a bound field is refused
by the same rule.

**Residency is chosen from what the adapter reports.** The properties a policy
needs — whether device-local memory is host-visible and coherent, and how much of
it there is — are the memory profile `IGpuDeviceContext` reports, filled by each
backend at device creation. A pure function then chooses per region:
write in place on coherent unified memory, a per-frame ring in host-visible
device-local memory where it exists, and a staged copy otherwise. Nothing
selects on a platform, product, or driver name, nothing is authored, and every
policy produces byte-identical region contents. A handheld with unified memory
pays no copy for what its memory already shares, and a discrete adapter pays one
dispatch per dirty region; a design that serves one of those devices by starving
the other is wrong.

**A quality tier selects a variant of a package with the same interface.** A
tier may change how a pass looks and what it costs. It may not change what a
pass reads, what an array holds, or anything the simulation does, so the
manifest and the mirror are functions of the document alone, and two documents
differing only in tier compile identical manifests, identical mirrors, and
identical state hashes. A tier is named from the one quality vocabulary,
`QualityTiers` (`low`, `medium`, `high`), which also keys a world's
`world.quality` presets, rather than from a second one. Packages carry variants
behind that shared interface, and a pipeline's selected tier chooses its
variant alongside its bound rows. The `default` variant supplies a package's
default implementation. Tier selection changes presentation alone; it cannot
reduce the highest-quality qualification requirement.

**The offscreen host's time is its tick count.** Its frames are its only
output, so it steps one tick per rendered frame, never several ticks in one
iteration after a slow frame, and it steps the next tick only once the root
reports the current tick's frame rendered. A frame that is not yet renderable
(a cold build, a rebuild, an input with no output for the frame) holds the
tick, composing it again, so the tick-to-frame mapping is total and no frame
shows an older image for a newer tick; a refused frame releases the tick, since
holding cannot render it. A wall-clock
catch-up would make the tick a frame shows depend on how long the frame before
it took: a script that waited a few ticks could read a GPU result before it
landed, and a capture's frame could reproject across several ticks. Stepping
per frame makes the tick a frame shows a function of the script alone. The
wall clock only keeps
the host from outrunning the world's rate. The windowed host keeps catching up,
because a player's simulation keeps real time, and so does a headless
authority, whose remote peers do; a headless host renders nothing, so no frame
needs a tick of its own.

**Bound rows are priced, and a capture reports the tick it shows.**
`FixedStepPump.Advance` can run several steps in one call, so a frame composed
after one tick may show a later one. For the simulation tick a scheduled capture
already does both. It fences, because the pump ends its burst at the armed
tick through `IFixedStepSimulation.AwaitsFrame`, so the host composes that
tick's frame before stepping on; only frame interleaving changes, never the steps. The
windowed and offscreen hosts also hold their clock: they
step no tick past the armed one until the capture is served or refused, and
refuse it by name after a bounded hold. Repeated window resizes delay serving
without advancing its tick or blocking the next scheduled capture. A pending
capture presents bound state and poses at fraction one. The scheduler also
reports: `WorldCaptureScheduler` refuses a capture served by a frame showing
another tick as `stale`, naming both ticks, rather than leaving it out of the
manifest. Bindings are priced too: a world's bindings appear in the cost report
as bytes per tick and bytes per frame, beside and separate from the
simulation's cycle bound, and a document over its ceiling is refused at
validation naming the pipeline and the binding. A state-bound parameter adds a
second tick, the one its regions were refreshed at, pinned by the capture hold
along with the simulation. A capture carries it as its region tick, so a
comparison of two captures can tell a skewed capture from a pixel difference.
Hardware observations run at the `high` tier and meet that device's
worst-frame bar.

## A far viewer draws a world's far product

**What a world shows of itself from far away is a product of its own, never a residency of the world.** At MMO scale
every zone, moon and server is a world and a player sees many at once, so seeing a world cannot cost holding it. A
sky `view` layer that asks for it (`farProduct: true`, `InfinityViewSpec.FarProduct`) draws the destination's far
product (`SdfFarProduct`): the world's static scene as its dresser draws it standing still, each mesh at the coarsest
level it carries, placed in the world, its vertices gathered into cells (`SdfMeshCluster`, vertex clustering binned by
facing so thin walls keep both faces), then chunked and levelled (`SdfMeshChunks.Bake`) so the view's draws pick a level
by the pixels they cover. Its materials are the ones its placed groups' triangles carry, in ascending order of the
source program's ids. Dynamic content (bodies, skinned or displaced meshes, glass, screens, a copy one audience alone
is shown) is absent: a far viewer sees ground and standing masses, never motion. So is everything incidental to the
world, drawn in its residency but not placed by its own document where it stands. One marker covers it, because the
product's question is the same for every case: does the world's document alone put this here? A copy or a draw says so
of itself (`SdfMeshInstance.Incidental`, `SdfMeshDraw.Incidental`), and an emitter whose whole emission is incidental
says so once (`ISdfSceneEmitter.Incidental`); the composition records the program instances such an emitter declared
(`SdfFrame.IncidentalInstances`), so the product leaves out its static groups as well as its copies and draws. Two
things are incidental today:

- Scatter, which is laid out only within its stream radius of the world's own views. A viewer far enough to be shown
  the product sees none of it, as the world's own residency shows none of it from there, and a product holding it
  would be named by where the world's viewers stand.
- A neighbour's geometry projected across a seam (`WorldAdjacencySceneEmitter`). It is the neighbour's own, which the
  neighbour's product shows, and a product holding it would be named by which neighbours are reachable.

**It is a cache kept in the mesh store, named by the world's plan before anything is baked.** A product is answered
once per document version of the world (`WorldDocumentVersion`). Its name is computed from a frame of the world alone
(`SdfFarProduct.Take` without a bake, then `SdfFarProduct.Read`): the frame's program is planned into bake groups
(`SdfMeshBakeGroup.Plan`) at the world's own far distance (`SdfFarProductOptions.FarDistance`, never a viewer's), and
each opaque, undisplaced group is named by its shape and material ids (`SdfMeshBakeGroup.Shape`,
`SdfMeshBakeGroup.MaterialOrder`, which no tier changes) at every placement the dresser draws it at standing still,
with each static authored mesh by its positions, and the options, under the bake's identity, whose closure the
derivation's code is part of (`SdfMeshBakeClosure.BakeRoots`). The frame comes from a residency the presentation holds
of the world anyway, or for a world none holds, from a composition of that world on the CPU that makes no residency
(`WorldScreenBinder.FarProbe`). A stored product is then a plain read on every boot after the first: no bake, no far
tier, no residency of the world it shows. Only a miss derives it (`SdfFarProduct.Build`), and the derivation names
and places from the same plan, so the name it is kept under is the one the next boot reads. One derivation of the
name serves both, so no second path can drift from it.

**A miss derives it from the residency's CPU products at the far tier.** The product reads each required group at its far tier
(`SdfMeshTier.Far`: the coarser of the group's floor and the rung under half the product's cell, its coarsest rung
where its box stays under the product's least size). While a product is derived, its source's bake demands that tier
of every static, opaque, undisplaced group beside what its views demand (`SdfMeshPathBake.FarDemand`), and the product
is taken once its groups have CPU results (`SdfMeshPathBake.FarReadiness`). A world's
residency demand is the union of its views' and its far viewers', and a far viewer's never asks more than the far
tier, which costs about what the world's floors do. Every residency of a world plans its bake at the world's own far
distance (`SdfFrame.PlanDistance`), whatever depth its views march to: a sky layer's frame ends its march at the
layer's `farDistance` and keeps the world's plan, so the residency a miss derives from holds the groups the name
plans, and `SdfFarProduct.Take` checks the bake's plan distance. The derivation places each group's CPU mesh by its
selector (`SdfMeshPathBake.DescribeFarMeshes`) at the plan's placements. A product is therefore derived once per store,
a shipped cache set carries it as it carries any mesh, and the log line of each product says `stored` or `derived`,
with a `missed` line naming the key the store lacked. The stored product is a library mesh: native storage under the
account, whose planes are let go while no view draws it. The derivation's tables are native and charged to one
workspace owner, and a refusal makes the product wait and ask again rather than fail. A product is derived from a
residency the presentation holds anyway, found at one door (`WorldScreenBinder.FarSourceOf`): the boot world's own, or
the routed scene of the world's endpoint (a door's glass onto it seen large, or a seat presented there) when the sky
view's session is proven to share that world's whole scene. A sky view of such a world draws its fallback until the product
is built and makes no residency of its own. A view of a world no residency here holds draws its fallback while the
store is read; only on a miss does it draw that world whole once, its residency demanding the far tier, build the
product from it, then swap to it. One consumer draws the world whole for a miss: a sky layer that a camera is fitted to
comes before a window (`WorldScreenBinder.FarSkyDraws`), so a window waits on the layer rather than joining the world's
scene beside it, and one whole residency stands while the product is derived. The publishing world authors what it shows (`render.farProduct`: the cell, and the
smallest part kept), since a far look is the author's choice.

**Its residency composes the product alone.** The view's scene is one emitter that emits the product's materials and
one static draw per piece (`WorldFarProductEmitter`), so the residency plans no bake group and bakes nothing; the
world's session emitter only dresses the frame with that world's sky, lights and exposure, measured from the fitted
camera (`WorldSessionSceneEmitter.ViewPointOf`). A view that draws geometry alone nests no view of its world's sky.

**A window seen small draws the product too.** A door's glass or a screen showing another world through a window
projection would otherwise join that world's scene and hold its whole residency however small the glass stands on the
display. A window session that authors `farProductBelow` (`WorldScreenSource.Session.FarProductBelow`, display pixels)
draws the shown world's far product while its whole glass spans fewer pixels than that, measured as its mesh demand is
(`WindowDemandOf`, over the share of the glass the fit covers, so turning away from a door does not switch it), and
joins the world's scene once it spans more, returning to the product only under three-quarters of the threshold, so a
viewer standing at it does not switch it every frame. The product is the one the world's sky views draw, kept by world
(`WorldScreenBinder.FarProductOf`), so a window never derives a second one. While it draws the product its own
residency composes the product alone, dressed with the world's sky, lights and exposure through the window's fit, and
opens none of that world's screens; while the store is read for the product the window draws nothing. A window that
authors nothing never switches, which is the neutral default; the standard portal glass carries the value as
`portalOf`'s `farBelow`, and the moon door sets it (`worlds/moon/link.puck`). Only a window whose session is proven
handed the world's whole scene switches (below). The switch is decided at one place (`WorldScreenBinder.FarWindowOf`), read before a window joins
or shares any scene, which holds the invariant that a window under its threshold holds no residency of the world it
shows once the store has answered for that world's version. Where it stops: while the store misses the version and no
sky layer fitted to a camera draws the world whole to derive it, the window draws the world whole, so the product is
derived from the residency it joins, once per store. A threshold is in pixels of glass, not of the product's cells: the product's cell
and least size are the world's choice for its farthest viewers, and what it leaves out is seen through a window from
the counterpart's distance, so an author sets the threshold by how the switch reads.

**Only a viewer handed the world's whole scene is shown its product.** The product holds every static placement of its
world, so a sky view or a window draws it only while the authority's proof says its session is handed what a whole
reader of that world is handed (`WorldSceneShare.SharesAuthority`, the access `WorldSessionAccess.Everything`). A
viewer handed less draws its world as its own session delivers it, as a view that asks for no product does, and neither
names nor derives a product. A product per disclosure, named by what each audience is handed, was weighed: it costs a
derivation, a store entry and a residency to derive from for every audience, while a partly disclosed view of another
world already draws that world through its own session; drawing the fallback instead would hide a world the viewer may
see. Invariant: a far product is drawn only into a residency whose viewer is proven handed the shown world's whole scene
now, and is named and derived only from such a viewer's content. One door enforces the draw: the content access every
view's own residency is made and kept under (`ContentAccess` in `WorldScreenBinder`, reached from `InfinityResidencyOf`
and `SessionResidencyOf`, the sky layer's and the window's) charges a source that composes a product as content
delivered under `Everything`, so none is made for a viewer handed less, and the frame's settle releases one whose
viewer's access narrows. The plan routes by the same proof (`SeesWhole`, read by `ReplanInfinity` and `FarWindowOf`;
a proof that comes or goes replans the sky), and the product's sources take it (`FarSourceOf`, `FarLayerSourceOf` and
the probe that names a product of a world no residency holds). Where it stops: the proof is the authority's word that
the scene identity it compares covers everything the product reads, which the disclosure's own invariants hold
(`WorldSessionObservation.SettleSceneProof`).

**A world another host's authority holds shows no product here.** A window's or sky view's session is an observation
of a world this host runs (`WorldInstanceHost.TryResolveObservedDestination`): a passive sky read of a world held by
another host's authority waits, and a window, or a read whose row starts, onto one is refused rather than starting a
copy of that world here, which would be a second authority showing it past its own admission. A client presenting a
world from its authority's stream is relayed the screens that show that world as the stream does (`WorldSessionRelay`),
each with a proof and the presented endpoint, so such a window switches as a local one does, its product derived from
the residency the client holds of that world anyway. A window or sky view of a third world, seen from another host,
waits on the owning authority relaying cross-world sessions and sky layers
([remote content](../plans/remote-content.md), step 7), with a proof of whether each session is handed the
destination's whole scene. Then the product is read as it is here, since its name comes from the delivered document
and options alone: the client names it from a composition of the relayed mirror on the CPU and reads its own store,
holding no residency of the world, and derives it on a miss from the relayed session's residency.

**The hand-over is the seam.** A sky view across a seam shows the far product; crossing the seam moves the seat into
that world, whose own residency draws it. Both draw the same meshes (the product is built from the drawn ones), and
the authored minimum size is what a pixel spans at the nearest far viewer, so what the product leaves out is under a
pixel where the hand-over happens.

Options weighed: following the source world's tier board in a scoped residency (the second-scene path) still plans a
group per placement and bakes whatever the board does not lead; reusing the world's own residency for the far view
keeps the whole world resident and unparked; per-group far tiers in the mesh store cost a draw and a bake per group
for every far world. The merged product holds one mesh a world, bakes nothing, and its triangle count is bounded by
the surface area over the cell squared. Keying scatter by its seed and placement rule instead would put every scatter
copy of the world in the product, which the world itself never draws from that far. Invariants: a far entry draws only
a product built from the document version its source's world holds now, enforced at
`WorldScreenBinder.FarProductOf`; and a product's name is a function of its world's document and options alone, never
of a viewer or a neighbour, enforced at `SdfFarProduct.Take`, which plans at the options' far distance and keeps
nothing incidental and no copy one audience alone is shown. Where it stops: the boot world's product is answered at boot
when its document offers one, whether or not a view will ask for it; an emitter that draws another world's geometry
must declare itself incidental, which nothing but its own code holds it to (`WorldAdjacencySceneEmitter` is the one
today); and while a product is derived, its source's far demand (`SdfMeshPathBake.FarDemand`) still asks the far tier
of a neighbour's projected groups, which the product then leaves out.

## The frame graph and nesting

**The frame graph is the centre of rendering, and the SDF engine is one pass
package in it.** The SDF engine began as the host. It composited panes in its
second stage, it owns the screen slots, it capped nested cameras through a
round-robin refresh budget, and post-processing and the overlay were nodes
chained after it. That
design grew from a prototype, and each capacity in it is a constant rather than
a planned cost. The replacement has to be better at every job the SDF engine
does. So composition, nesting, sources, and output belong to the graph, and
the SDF passes become a package the graph schedules like any other. The move
happens behind a capability matrix generated from the engine's code, so no
feature is lost by accident.

**The frame graph is a document, `puck.render.graph.v1`.** Worlds are runtime
data, and a world should be able to add a pass or a view without new C#. Shader
pipelines are already JSON documents planned by one planner, so a C# graph
declaration would be a second way to say the same thing and could not be
extended by a world. Engine passes ship as packages that the document names.

**A nested view is a graph instance, and a view that sees itself reads its
previous frame.** Every view, from the main camera to a pane to a camera on a
screen, is an instance of a graph, and nesting is one instance reading
another's output. Instances render on demand, at the extent their on-screen
footprint needs, at their own rate, and once per frame however many consumers
they have. A self-reference goes through the planner's previous-frame edge, so a
mirror shows the previous frame, and a same-frame cycle is refused because no
order of passes can satisfy it. The main view, the panes, the split-screen
seats, and every camera and session a screen shows run as graph instances this
way; a camera view is an `sdf.world` instance that reads every view, itself
included, at its previous frame, so a screen showing its own view samples the
output completed before this frame and never the one being written.

**Post passes are passes of the synthesized root graph.** A world names them in
`views.post`, each row written the way a graph document's `packages` row is,
less its ports: the root runs them in order over the composed frame, after
every view and pane is placed and before the overlay, and each reads the frame
the pass before it wrote. A `views.graphs` row per post pass was rejected. A
row is an instance that another instance reads, so a post pass written as one
would run over the world before placement rather than over the composed frame
with its panes, and each would cost an image and a node of its own. A
post-process package is declared once, in the render graph package catalog,
with its stages, members, config and interface, rather than as a manifest
beside a package, so it ships the way `place` and `overlay` do.

**Sources are classified by how an image arrives, and producers register by
id.** The three transports are uploaded, imported, and rendered, and
`Surface`'s CPU-pixel, shared-handle, and same-device kinds already describe
them. Naming a source kind after its producer, such as a brick or a desktop,
was rejected: a second emulator, a Linux capture API, or a video decoder would
each change the schema and the planner. Instead, a producer registers under an
id, and the graph names only the id and the transport.

**A source's content class decides its verification and privacy.** A
deterministic source, such as an emulator framebuffer, is exact, so it gets an
exact pixel verdict. An external source, such as a desktop or a camera, is
private and nondeterministic. It never reaches simulation state, replays, or
the state hash, and captures replace it with a fill or refuse. Presentation
sources follow the ordinary float rules.

**The pipeline owns the mapping from a hit back to a source's pixels.** The
pipeline draws the source, so it is the one component that knows the UV
layout, crop, letterbox, and warps involved, and it publishes that chain as
data. Three destinations consume the mapping:

- Simulation input inverts it in fixed point from document data, so a light
  gun aimed at an emulated game stays deterministic.
- Host passthrough sends pointer and keyboard events to an external window,
  such as an author's editor shown picture-in-picture, where floats are fine.
- Presentation hover can use GPU picking.

Passthrough exists only for a source the local user opened. A world document
arriving through a portal must never be able to type into the player's
desktop. Focus stays with the input system, which reads the mapping. The local
user opens a source in one of two ways, and nothing else counts: the
`source.passthrough open` verb typed at the host's own console, or a physical
press on the framed picture of a window capture's screen that a local seat
engaged in the world the host booted (never a world reached through a portal
or a session view), mapped through the screen's published mapping to the
window's own pixel. A physical press is a pointer press the window pump
delivers to the input filter, or a local pad's press: a binding's dispatch of a
known `gamepad.*` control that a local device reported
(`WorldPassthroughPad.IsLocalPad`). Engaging such a screen, by any principal
(a console `body.engage`, a peer, an addon, a replay), only shows the window;
the press opens it. The engage's own provenance is not what decides: a seat's
channels can be driven by a co-driving addon or a scripted signal, so the
engine cannot prove an engage was the local user's, while a press only the
local machine's own devices produce can only be. A pad counts beside the mouse
because its signals enter the input router only from the local gamepad
capture, stamped with the device that reported them; every scripted or remote
door into the router (`player.signal`, a wheel sector, an authored command, a
typed line) carries no device or no binding origin, and a probe's axis is no
gamepad source, so each is refused by name. A world document's binding page
chooses which pad control means which pointer act (move, scroll, a button, an
arrow key), and a route's `padPointer` its feel; neither makes an act happen.
The source closes when the seat no longer frames the screen, as when it leaves
(`WorldSourcePassthrough`), and the reserved chord, Control+Alt+Escape, leaves
in one step while a seat frames such a window. A document still never authors
a passthrough destination: `route.input: Passthrough` is refused by name.

**The engine's generated declarations are committed and checked against their
generator; compiled binaries are build outputs.** The includes the C# model
owns, `sdf-isa.hlsli`, `sdf-render.hlsli` and the `*.interface.hlsli` of each engine package and
SDF kernel interface, are written by `puck shaders generate` and tracked in
Git, because the engine's kernels include them from the source tree. CI runs
`puck shaders generate --check`, which regenerates each in memory and fails on
any difference, on a checked-in interface include no generator owns, and on a
package whose include is missing, so a committed include cannot fall behind
the model. A world's own pipeline passes commit nothing: the loader generates
their declarations in memory, and a package carries them. Compiled `.dxil` and
`.spv` files are ignored by Git and built by `build/Shaders.targets`, and CI
builds the packages that ship. Every build host already needs DXC. DXIL is built
on Windows alone: Direct3D 12 is its one reader, and DXC's DXIL is not
byte-stable across hosts, so a build elsewhere compiles SPIR-V only and the
cross-host check compares SPIR-V ([freshness](../reference/shaders.md#freshness)).

**A kernel nothing dispatches is deleted rather than kept for the sweep.**
`sdf-child`, `pixelate` and `viewport-composite` compiled into shipped
bytecode that no code loaded, so each build paid for them and each reader had
to discover that they did nothing. Keeping them until P14's final sweep was
rejected: dead source is not a reference anyone needs, and history keeps it.
The same rule removed the SDF-side `resample.comp.hlsl` once the graph's package
library held the one resample pass, now the `place` package. The pixelate
interface fixture under `tests/Puck.Shaders.Tests` is its own copy
and stays with the spike.

**Seats and camera views share one SDF residency, and each renders as its own
instance into its own output.** One `SdfWorldResidency` serves a world. Each
composed view is an `sdf.world` instance of the render graph that runs the
package's passes, mask through composite, over the residency's tables into its own
output. The graph places each output into its seat rect with the `place`
package. Everything a frame's views have in common is therefore shared by
construction: the program upload, the mesh bake and its meshes, the glyph atlas,
screen sources, lights, decals and volumes. Camera views carry their restricted
quality in their own pass blocks and sample screen images through their own
instance's reads. Separate residencies per seat have these costs:

- Each seat residency would upload its own program and tables, costing N times
  the table memory and N times the uploads.
- Each would plan its own mesh bake; the shared mesh library spares the
  re-bake, but every seat would still hold its own region of the same meshes.

N seats cost N instances' passes rather than one dispatch whose Z dimension is
N, and the counted work shows that cost. That holds for seats, which are few
and large.

**Secondary views are one view system, and a view earns its rate from what
moves in it.** A session window, a portal, a mirror, a screen's camera and a
sky view of another world are many and small, and a hub shows dozens, so one
instance a view makes the frame thread's recording, the device's fixed
storage and the installs on a window's growth all scale with the views a
client holds. Three rules replace that, tracked in
[the GPU frame's budget](../plans/frame-budget.md#the-frames-architecture-what-is-left):

- A view's cadence follows the motion in its image under the perceptible
  step (`SdfUpdateRateTiers.PerceptibleStepPixels`): its camera's measured
  motion across the image and the fastest content its world reports, never an
  assumed parallax. Rejected: a fixed budget of views a frame, which makes a
  view's rate depend on how many others are in sight, so the same window
  judders in a hall and not in a corridor.
- A view owns its published image and its history. The working storage of its
  pass family is leased by extent octave from one pool a device, for the
  frames the view renders. Rejected: shrinking a held view's own storage
  (built, `WorldViewGraphHost.ReserveShrinks`), which still installs a graph a
  view and an extent.
- The views of one residency due in a frame render through one pass family
  over an atlas, a tile naming its view. Rejected: one dispatch a view with
  the recording made cheaper, which keeps the per-view barriers, binds and
  command lists that a hub multiplies.

The invariant is that a view's image comes from one camera and one frame of
its residency whatever storage it shares; the lease a view holds from its
recording to its submission's retirement is the door.

**The lights and the sky are generated records in World-group tables.** A
hand-numbered environment table is a second hand-kept layout beside the frame
data, and carried in every pass block it makes every dispatch bind constant data
that only the sky, shadow and views passes read. The lights table and the sky's
block and layers are C# records whose HLSL declarations are generated
from the types, written as regions that owe only the words that changed, and
referenced only by the kernels that read them, so a pass block holds the view
and frame values alone.

**Temporal reconstruction is Puck's own complete implementation.** The Steam
Deck floor needs render scale to be cheap without looking cheap, and SDF
shading is the dominant per-pixel cost. A vendor upscaler first was rejected. It is a
closed or platform-specific dependency, and it knows nothing about SDF
surfaces, nested sources, or screens showing live content, which all need their
own motion and reactive masks. The package produces the inputs vendor upscalers
expect, so one could still be added later as an alternative pass.

**A failure is contained by the instance or residency it belongs to.** A frame
recording that fails before its submission is its render node's outcome: the
node keeps its last image, names the failure once and records again the next
frame (`ShaderPipelineRenderNode`). A residency's background GPU work
(`SdfGpuWork`: the bake's sampling, the mesh landing, the lighting) failing is
the residency's: its service is left faulted, its next upkeep gives the tables
back to the device's retirement and names the failure, whole the first time,
and its next preparation builds new tables (`SdfWorldResidency.ServeWork`),
while the frame, every other residency and the host go on. Shared work fails
where its fault lies: a mesh whose words the mesh region's landing cannot write
is set aside, its draws absent, rather than faulting whichever residency's
service took the shared job. A device loss is the host's alone to recover from.
Letting such a failure end the host was rejected, since one world's defect
would then take down every world a player stands in.

## Global illumination

These decisions shape the [illumination plan](../plans/illumination.md),
which holds their build order.

**Indirect light is an irradiance volume traced on the GPU against the baked
meshes.** The frame walks no field, and worlds are mostly static, so bounce
lighting is cached rather than retraced per pixel. Each residency shares one
three-level nested volume (`SdfMeshIrradianceProbe.Levels == 3`) among its views.
The finest window uses the tier's spacing and dimensions; the storey level's
32×24×32 window uses 4 m × 2 m × 4 m cells and the coarsest 32×12×32 window
32 m cells (`SdfMeshIrradiance.LevelsOf`). Compute kernels traverse the CPU scene's
uploaded two-level hierarchy of static mesh draws; views and later bounce sweeps gather the eight probes around a
receiver through the same visibility rule. Moving bodies receive this light
and cast none into the static volume.

Each toroidal window reuses cell-keyed slots and publishes only once all its
slots are measured. Its centre encloses the residency's view cameras when
they fit within the window's middle, otherwise it follows the first camera.
The CPU probe cache is a cache of its window: each level keeps the probes of its
window grown by the band that holds the window still (an eighth of it a side),
and forgets the rest once the window has moved, so the cache is bounded by
residency, not by where the camera has been. A move publishes the window at
once; the forgetting and the refill of the moved slots run on the volume's
upkeep, a bounded run of slots for each hold of the volume's gate, so a camera
cut costs the frame no scan of a window or a table. Full demand-point windowing and
scene scope are open work in
[the streaming and memory plan](../plans/streaming-and-memory.md).
A still cell reuses its measurement until the lighting or geometry changes.
[The handbook](../rendering/sdf/handbook/lighting-and-shading.md#the-mesh-paths-irradiance-volume)
owns its layout, costs and limits.

**Background work belongs to the engine job system.** Its budgeted jobs make
GI proportional to change: newly landed geometry re-measures only probes
whose measurements it can affect. This is the
[job-system and GI scheduling work](../plans/engine-job-system.md#build-order),
rather than a second executor.
[`SdfMeshIrradiance`](../../src/Puck.SdfVm/SdfMeshIrradiance.cs) builds scenes
on the thread pool and reuses unchanged geometry hierarchies. Its probe client
(`SdfMeshProbeGpuWork`) shares the bake's `SdfGpuWork` service: GPU selection
classifies the window's owed work, compute traces and relights it, and indirect
dispatch consumes the compacted relight list. Changed scene boxes retrace only
the probes they can reach. The GPU keeps hit words and publishes measured
records through fence-completed, scene/window-checked copies; old data remains
visible until its replacement is ready. Camera exposure queries use the same
service and shading function. CPU traversal and shading remain the diagnostic
reference. Placement judges every origin by its own trace's hits. The CPU
hierarchy still answers the coarse levels' sheet test, and one nearest-surface
query for each probe whose centre is not clear, which places its pushed trial.

Scene updates preserve unchanged geometry addresses. The shared range allocator
places a replacement's top hierarchy and instance records beside the published
scene, and a worker serializes only those records and new geometry. B1 stages
bounded blocks through `GpuRegion` under its host-time, byte and GPU budgets.
The root is the publication point: no query is admitted during replacement,
and old allocations retire only after the new root's upload fence. Admission
then checks the mesh placements again, so a relocation during staging cannot
pair a scene's instance addresses with another mesh layout. Repacking and
uploading the whole trace scene for a field's one changed mesh would make
frame work proportional to world size.

Visibility is an any-hit query: GPU `sdfProbeOccluded` and CPU `Unblocked`
stop at the first accepted triangle, sharing their nearest-hit walk's node
and triangle tests. Shadows, light bits and camera visibility use this door.
The shared scene builder certifies each hierarchy at no more than
`SdfMeshProbeTrace.StackDepth - 2` edges, forcing median splits when necessary.
A hierarchy that cannot fit is refused by name. CPU and GPU walks count stack
overflow as an assertion failure rather than silently ending a walk.
Within each work priority and eight-cell distance band, probes run in Morton
cell order to keep neighbouring origins together without changing their rays.
The budget diagnostic samples median and oldest lighting age per level so a
coarse window cannot hide the finest window's response time.
Under changing lighting, the selection kernel interleaves coarse levels by a
stable cell phase. A level's age bound scales the authored target by its
interleave; reaching it forces eligibility and age relative to it takes
priority. Geometry and publication work bypass the gate. Unchanged lighting
takes whole bounce sweeps. A sweep retains its initial phase across listings,
even when later batches shade under newer lighting, and a lockstep drain always visits every cell from
no bounce. These bounds describe demand under the budget, not guaranteed wall
time when the device is overloaded.

Indirect capture precision is authored as `render.indirect.lightingGrid`.
Its neutral engine default is continuous; the standard chooses angular and
radiometric steps. Directional records used for the lighting key and shading
come from one snap function. The sky radiance each probe ray carries (the
sky texels the relight and the meter read, and the only sky a capture is
compared by) uses a fixed quantum
per colour channel and power-of-two range, rather than a tolerance relative
to an earlier capture. Converged captures compare the resulting values
exactly, including with a zero grid. Thus a frame's drained bounce depends
on its own lighting, scene and window, not when earlier captures happened.
Crossing a grid boundary still drains from no bounce; within a grid cell the
moving sun does not owe another full window. The same grid governs ordinary
asynchronous captures; coarse-level interleave remains a separate work policy.
Below its bound, a probe outside every local view's frustum gets less age
priority, and a probe whose last light changed gets more. Neither weight
removes work. Overdue probes ignore both weights. The budget diagnostic
reports ages inside the first frustum and outside it so the demand weighting
can be measured independently of whole-window ages.

Software compute is the baseline on both backends; no ray-tracing hardware is
required. The trace device law requires exact identities and discrete flags,
scene-scaled float tolerance and independently intersected near ties, with an
injected skipped subtree as its negative control. It qualifies its corpus,
not every possible authored geometry. A settled capture remains waiting while
its prepared lighting or exposure is pending; background work continues to
completion before that frame can certify a still. Throughput and the one-frame
lockstep target remain measurement obligations in the
[illumination plan](../plans/illumination.md#after-the-gpu-trace).

**Visibility is measured as local first-hit surfaces.** Each probe holds a
12×12 octahedral surface map. One bounded closest-hit ray per texel stores an
FP16 distance and a packed surface normal; a negative distance marks a miss
and its measured reach. Neighbouring samples fit a cached normal-gradient
curvature per texel. Four reflected angular taps reconstruct local surface
patches and test the receiver against them, with a smooth surface-gap and
coverage fade. A finite blocker affects its sampled angular footprint rather
than extending an infinite plane through the scene. At the finest level,
where a tap blocks the receiver, a tap whose ray never got past that
blocker's surface by the receiver's distance carries no evidence about the
receiver and leaves the coverage: the receiver standing in front of the
surface that tap met says nothing of a view past the blocker. Counting such
taps as clear lets the ground outside a wall, seen in front of the wall's
base, and the rays running clear past the end of a wall seen at grazing light
the inside of the wall's foot and of a room's corner with the outdoor probe's
sky. A tap whose ray crossed the blocker's plane clear still counts, so a
receiver eases over a texel past a finite block's edge. Coarser levels close
walls on sheets instead, since their metres-wide taps would close a hill's far
slope under this rule.

[`SdfMeshProbeDepth`](../../src/Puck.SdfVm/SdfMeshProbeDepth.cs) and the views
shader's `sdfMeshProbeDepthVisibility` share that rule. Gather weight is the
trilinear share times a smooth distance fade from probes behind the receiver
to probes half a cell ahead of its surface, times depth visibility. The fade
uses the receiver normal and the relocated probe position. A fixed 5 cm normal
bias stays independent of cell spacing. The lookup clamps to boundary probes,
but visibility tests the actual biased receiver. Outside a window the facing
fade eases to one over the first cell, so normals turned away from the window
can still receive its measured light.

**A view gathers once for what its pixels can show, across its cells and its
frames.** The gather itself is the contract the CPU twin holds
(`SdfMeshIrradiance.Gather`); how often a view runs it is presentation. The
probe lookup gathers at one representative pixel of each cell of four pixels
a side, and every pixel blends the representatives of the four cells about
it: each by its bilinear share, weighed by how nearly the pixel lies on the
representative's surface (`sdfProbeBlend`: off its tangent plane by no more
than the 5 cm normal bias, a cell's pixels, or what a smooth surface turns by
over the distance between the two, and normals within about eleven degrees).
The volume's light varies over metres and a cell spans four pixels, so the
blend loses nothing a view can show, and it leaves no cell's edge on a
surface, which sharing one gather across a cell did. A pixel none of the four
serves (a leaf against a wall, the far side of a crease) shares one of its
cell's extras with the cell's other such pixels compatible with it
(`sdfViewsProbesCompatible`), a gather taken at the first of them, so the
blend never crosses a depth or crease edge the record shows. A tolerance in
metres alone would have every pixel of grazing or distant ground gather for
itself. Every view also keeps each representative's
gather for its next render (`sdf-probe-history.hlsli`), a nested view
(a portal, a window, a painting) at the extent it is shown at, so a secondary
view's lookup costs what moved in it rather than its whole image each frame. A
kept gather validates itself against the receiver it was taken at, so reuse
needs only the preceding render's camera and grid, never jittered history, and
a view that does not reconstruct over time keeps one as a temporal view does
(`SdfWorldPackage.IsTemporal` names a temporal fragment by its history color,
not by any history resource). A receiver
projected into the preceding view reuses a kept gather it passes the same
tolerance against, measured from the receiver the gather was taken at, so reuse
never drifts. A kept gather stands while the published geometry's serial is
the one it was taken under (`SdfMeshIrradianceParameters.Geometry`, which a
retrace of a held probe or a window laid out again moves, and which no other
publication of any volume in the process shares, so an entry validates itself
whichever render wrote it), and past a window's
move only where it read no stage another window's place decides and its level
still holds the receiver inside one cage; a gather that met a missing probe is
never kept, since the probe landing moves no serial. The blended light is read
again every frame, so a relight shows at once. Views reads a traced light's
probe visibility from the slots its pixel blends, each of which holds the light
bits every measured corner sees and any sees with those corners' summed weight
and lists the lights they disagree on (`sdfViewsLightVisibility`). A glass pane is lit apart from the surface behind it, so the glass
pass keeps its nearest faces' gathers in a history of its own on the same
functions and test, one entry a cell written by the cell's first pixel; the
glass pass draws nothing in a frame with no glass in view, and the render graph
keeps a history its one writer skipped as its last write left it. A gather costs each corner's angular surface test, so a lookup that
gathers only what changed costs a pass in proportion to motion rather than to
the view's pixels, the headroom heavier worlds' views need.

**Coarser levels supply reach without overriding fine visibility.** A receiver
uses the finest published window containing it within its boundary probes,
or the coarsest published level beyond all windows. A coarser level never
answers inside a finer window: its wider angular footprint could miss a thin
wall the fine level measures. If the selected level's bounded gather has no
support, the same probes extrapolate past measured reach: a measured surface
still blocks, while a missed ray no longer invents a far blocker. This read
reports `measured=0` and supplies no traced light visibility. It
estimates unmeasured light rather than painting every far surface black.

**A level answers only in the share it measured.** The chain's first stage
that answers contributes its share: its weight over the same cage's front
weight before visibility, clamped to one. The rest comes from the next stage
over another cage, and only the last stage that answers is normalized to what
remains; a receiver reads sixteen probe slots, pre-scaled by their stages'
shares. A finer level answering past its window keeps its whole share over
the inner half of its surface reach and eases to none at the reach, so the next
stage takes a receiver over across a band rather than at a line one probe row
tall. Levels are a table per tier with a spacing per axis: the middle level's
4 m × 2 m × 4 m cells put a probe plane in every storey 2.4 m or taller,
which no isotropic coarse level does (an 8 m level had one in every other
4.5 m storey, and its single corner across a slab lit a whole storey). The
[illumination plan](../plans/illumination.md#after-the-gpu-trace) holds the
options this rule left open.

**A coarse tap on a sheet closes; a coarse tap on a solid's near side does
not.** One visibility rule holds at every level: the taps that block a receiver
on solids close it only as a majority, and the taps on sheets close it at
almost any share. The trace marks a coarse level's hit a sheet when the scene's
exact distance shows no solid thicker than 2 m behind it (a surface lies within
0.45 of that thickness of the point half of it inside): a slab, a wall or a
slab's edge is a sheet, with another space beyond it; a hill's near bulge, which
a coarse probe's metres-wide taps alias in front of the slope it sees, is a
solid. A conservative ramp at every coarse tap darkened one clear corner in six
on curved hills; a tolerant one let the 32 m level light a storey through its
slab. Measured along the normal alone, a slab seen edge-on reads twelve metres
thick, so the test is the solid's medial thickness, not its depth along a ray.
The finest level marks no sheets: its half-metre taps resolve slabs themselves,
and its minority tap on a thin finite object (a railing, a hanging sign) lies
beside the receiver's segment.

**A view with no cascade takes the sun's visibility from the volume.** A view
that draws no directional cascade (a session or screen camera's reduced quality,
or `world.shadows off`) reads each shadowing directional light's visibility from
the probes about the surface, as a traced point light's: every probe records
whether its own ray toward the light is clear, recomputed on each relight, and
the surface takes the weight of the measured probes that see it. Without it the
100 klx sun lit every interior face turned toward it.

**A light no cascade measures is shadowed by the probes and the occlusion
together.** A light's visibility is one value, computed once
(`sdfLightInputs`) and read by both the default response and an authored light
phase (`light.visibility`). A directional light with a cascade slot reads that
slot's measured shadow, which resolves every scale. Any other directional or
point light has nothing measuring its shadow at the surface. It takes the
probes' share (one for an untraced light) times the surface's ambient
occlusion. The probes resolve only their own spacing, and the occlusion stands
in for the contact-scale shadowing that nothing measured. Because the one
value serves every kind and every consumer, an authored program that multiplies
by `light.visibility` shadows a lamp exactly as the default response does. A
cel band then treats a lamp's probe shadow as it treats the sun's cascade
shadow. An author who wants the parts apart reads `light.probeShare` and
`light.occlusion`.

**Relocation takes the nearest clear candidate.** An embedded or too-near
centre first tries an exit from the nearest surface, then quarter-cell grid
candidates in increasing distance order within half a cell on each axis. Each candidate
must clear nearby geometry and a 32-ray short-range back-face check before
its full radiance measurement is accepted. There is no openness score. The
surface map, sky and radiance cubes, and light masks use that same origin.
Only each probe's own measured cubes publish; neighbouring cubes are not
borrowed through a doorway. Sky visibility comes from the full-reach radiance
rays with their cosine weights, not from the bounded surface-map rays. The
exposure meter keeps its exact camera-to-probe scene tests.

`SdfMeshProbeTrace` and `shade/sdf-mesh-irradiance.hlsli` hold the packing,
sampling and CPU/shader sync contract. Surface samples have
finite angular resolution and do not certify geometry below it.

`world.probe` marks changing or unpublished reads unsettled and names the
published and replacement windows. Lighting comparisons use settled bakes and
irradiance, fixed matching cameras, and both Direct3D 12 and Vulkan.

**Considered, and set aside.**

- **A world-space radiance cache traced through the field.** Its probes and
  receivers proved every launch and every sealed boundary through the
  interpreter, so each ray paid the whole field walk on the GPU, and it needs
  the field in the frame, which the frame does not walk. It was
  replaced by the volume; its design is in the repository's history.
- **Screen-space indirect light over a probe fallback.** It is per view and
  view-dependent, so split screen, mirrors and portal windows multiply it and
  disagree, and it cannot see behind a wall from the camera.
- **Radiance cascades.** In screen space they are per view and per frame. In
  world space a dense volume of short intervals costs memory and updates in
  proportion to volume rather than surface area.
- **Per-pixel path tracing with reservoir reuse.** Several traces a pixel a
  frame, per view, is beyond the floor device's budget.
- **Indirect light baked per prototype or into lightmaps.** Either bake is
  static, while lights key on clocks, worlds are edited live and a
  bounce depends on a placement's neighbours, not its prototype.

**Off is the image without it.** With indirect light off a view takes the
authored fill, and no volume is traced.

### The probe volume's work list, publication door and readiness

The layer between the trace and its readers decides how work is chosen and
priced, how a finished job becomes the published record, and how the volume
says whether it is ready. Each question has one mechanism, because an
independent audit found separate mechanisms for them overriding each other.
The trace scene and its traversal, placement and coverage, the relight
kernels and record format, withdrawal and eras, the toroidal windows
(`WindowLow`), the camera and medium sample, the CPU reference and the bounded
readback sit beside this layer and are unchanged by it.
[Probe lighting](../plans/probe-lighting.md) holds what is still open.

**A probe has a record, a dependency and a deadline.** A probe is addressed by
its level and world cell. The record is what readers see (the device's
feedback slot, and on the host the cache entry and the slot key). The
dependency is the geometry serial, the hit slot and its token that the
record's fixed hits were traced under. The deadline is when the light it shows
stops being within its level's age bound under the current lighting. A change
to the inputs (geometry, lighting, windows, era) changes what is owed. It
never rewrites a record by itself; only an accepted job does.

**One work list.** The worker lists the cells that owe work and classifies
each before anything is charged (`List`, classified by `ClassifyHits`):

- *Trace:* no hits it can use (no owner, or a change meets its placement
  region).
- *Relight:* its hits stand (no remembered change reaches their recorded
  reach), or only its lighting is stale.
- *Check:* a change reaches its rays' reach but not its placement. Only the
  device's selection (`sdf-probe-select`, `SelectBatch`) can say whether a ray
  meets it; `Affected` is the CPU's half of classification.

A trace is priced as one trace unit, which includes the relight that makes its
record. A relight and a check are priced as one relight unit. When the device
turns a check into a trace, the difference is charged against the trace bank.
A bank may go into debt by at most one batch, and later grants repay it. The
list carries each entry's deadline, so the readiness below reads what is
still owed without listing again. One listing visits each window cell once;
one batch holds at most `DrainBatchProbes` probes; at most `RelightsAhead`
batches wait on the device; a device job is cut to the live frame allowance at
the kind's measured rate, and a relight job by its predicted rays, which price
a point light by its range plus the probe's reach, as the shader tests each
hit (`RelightRays`).

**One publication door.** The views, the relights, the readback and the
volume's own bookkeeping all name the same accepted generation of every
record. A reader never finds a record the volume has not accepted, and what
the volume accepts reaches every reader whole and in order.
`SdfMeshIrradiance.Accept` is the one place a relight's results become the
volume's record and the one place a generation begins; it works with the one
job that writes what readers see, `SdfMeshProbeGpuWork.RecordPublish`.
Publication is generation-indexed, in four steps:

1. **Relight into a stage.** A batch's relight jobs write their results into a
   stage (`SdfMeshProbeGpuWork.Stages`), a buffer no view, relight or read
   binds. A trace writes its hits into a fresh hit slot no cell owns. So an
   answered batch has changed nothing a reader can find, and a batch that is
   cancelled, refused or superseded leaves nothing reachable.
2. **Accept on the host.** Once the batch has answered, `Accept` decides each
   row in one hold of the gate. An accepted row's cache entry, slot key and,
   for a trace, hit slot owner change together (`AdoptGpuHits` runs inside the
   acceptance). Every step of a row that can fail (`ProbeCache.TrySet`) comes
   before the row's first change and changes nothing where it fails. The rows
   accepted take the next generation (`m_generation`), which each cache entry
   carries (`ProbeData.Generation`).
3. **Publish in one step.** The accepted rows, and no others, are copied from
   the stage to the feedback table, its list plane, the hit cache's results
   and the light masks by one publish step (`SdfMeshProbeGpuWork.Publish`),
   recorded in one submission on the queue the views and the relights share.
   The service admits a step only as the generation after the one its table
   shows (`TryTakeStep`).
4. **Show.** When the device has run the step, the volume notes it
   (`NotePublished`): the views' signature moves, and the volume stops reading
   as unsettled.

What enforces it:

- **One writer.** `RecordPublish` is the only job that writes a record, a
  list, a mask or a cached result. A relight writes its stage.
- **One order.** A publish step is a call of one part on the worker's ordered
  door (`SdfMeshProbeGpuWork.Publish`, `Fill`). The service runs every part of
  a call after exactly the calls begun before it, so a job the worker builds
  from the volume's state reads a device that shows that state's generation,
  however the batch was cut and whenever its parts ran.
- **No lost step.** A step handed back before any of it reached the queue is
  offered again ahead of every other job. A step that cannot run ends its
  publication (`LosePublication`). The worker leaves a listing only once it
  has waited out every step it began, and a generation still accepted and not
  shown then ends the publication too (`FinishPublishing`).
- **Nothing outlives its publication.** `EndPublication` is the one writer of
  the publication's serial. The slot keys lie in words made for one
  publication (`VolumeWords.Publication`), the hit slots and their owners are
  kept for the publication the worker listed under (`FitGpuHits`), and the
  device table is made for one publication (`HoldsFeedbackOf`), so an ended
  publication leaves no key, owner or record standing, and nothing has to be
  cleared in place.
- **A read names its generation.** A record read answers with the generation
  the device showed as it read (`ReadRecords`). The host describes a cell only
  when its entry was accepted at or before that generation and the cached
  output carries the entry's relight revision.

Where it stops: a view reads the device's generation, which trails the
volume's by the steps in flight; it is always one the volume accepted, and the
volume reads as unsettled (`Dirty`) until the device has caught up, so a
settled reading and a lockstep frame see every generation accepted.
`TrimGpuHits` drops the hit owners of cells outside the windows, and such a
cell is traced again when a window returns to it. A volume traced on the host
has no device to trail: it shows a generation in the hold that writes the
accepted rows' records into its words (`StoreLanded`), so it reads as
unsettled while its cache holds rows its words do not.

The stages are what the door costs in memory, charged to the lighting
reservation (`Reserve`). At the High tier (73,728 slots) the feedback table (a
record of 243 words and a list of 16 a slot) is 72.8 MiB, the hit cache (430
words a hit slot, 90,112 slots) 147.8 MiB, and one stage (384 words a row,
`DrainBatchProbes` rows) 12.0 MiB, four of them for the batches on the device
at once. A design that published from the relight's own job would hold one
stage, 36 MiB less, and is set aside because it shows results before they
are accepted. The other correct forms cost more: a
second copy of the table to flip between costs 72.8 MiB and still has to carry
forward the slots a batch did not write, and an index word a slot, flipped to
publish, needs the same spare rows as the stages and adds a dependent read to
every probe the views fetch, on the frame path. The publish step copies 399
words a row (record, list and cached output), which any publication of a row
must write once, so the door adds no copy; it adds a submission, one more job
a batch through the service's four slots, priced by its rows and the slots its
keying rebuilds (`TryTakeStep`). Every job that reads or writes the
publication (relight, selection, camera sample, record read) stands by its
scene and publication serial; a trace or structure job stands by its scene.

**One readiness, published through residency's record.**
`SdfResidencyReadiness.Lighting` (`SdfLightingReadiness`) carries the
volume's verdict. Its ticket names the volume layout generation and lighting
era, and its camera revision names the staged display demand. Within a ticket,
later work can make a settled reading partial again. The verdict has three
parts: **lit** is what the edit clock waits for (no settling term holds, or
something moves and the owed work is within its bound); **settled** is what a
reading waits for (lit, and at rest no history fill runs or is owed); and
**behind** is the device's own shortfall (something moves and owed work is
past its bound). The relight's verdict is read live from the earliest deadline
among the listed entries not yet landed (a suffix minimum over the list's
order, read at the worker's cursors), accepted rows whose generation has yet
to be shown, the probes the listing deferred by phase, and the first capture
newer than the list, at its capture time plus the finest bound. The verdict
turns at the deadline. A probe's deadline clears when its generation is shown.
A deadline that passes while no term holds (a probe deferred by phase, whose
wake a later staging turns into work) still keeps the volume from settled
(`relight-due`). The listed lighting and its deadline are published together,
under the gate the verdict reads them under.

The volume stamps each geometry event with its time: window moves, newly
demanded receiver cells, scene installs and layout changes. A listing with no
refused row and no check that could still become a trace certifies its events
through the last accepted trace generation, and the events are paid when that
generation is shown and the refill is done. Geometry debt is the age of the
oldest unpaid event. The event list holds 64 events; the oldest two merge,
keeping the older time under the later serial.

**Viewers come from residency's demand snapshot.** `SdfMeshDemand.Display`
(`SdfDisplayDemand`) supplies the mapped cameras, reach, roles and revision
for probe windows and receiver admission. The windows use rendered, borrowed
and anticipated observers. First light and camera samples count the rendered
observers, and camera samples use their view identities and cuts. The volume
supplies the support margins for probe receivers and bounce. `WindowAnchor`'s
look-ahead and the middle level's spacing are authored (`render.indirect.window`,
`SdfIndirectWindow`) with a neutral default, centred and 4 m on every axis; the
standard authors the look-ahead and the storey spacing.

**Identity: what a scene holds.** A scene's identity is its draws' key and the
emitter eligibility of its materials under the frame's appearance
(`SdfMeshIrradianceScene.Emits`). A material that comes to emit, or stops,
makes the next scene build due with the same draws. The build reuses every
geometry, and the empty change tree leaves every hit standing, so the edit
costs a relight and no retrace.

**Lockstep.** A drain lists every probe of the windows. Its first pass relights
each from no correction, history or draw count, whatever the bounce setting,
so a lockstep frame's light is a function of its scene, lighting and window
alone. Three things keep it so:

- **Every row is accounted for.** `Accept` is the one door a row is accepted
  through, and every row a batch held that did not pass it is counted
  (`NoteRefused`), whatever refused it. A pass with one counted certifies
  nothing: the drain stops before it prunes or keys, and the volume stays
  owed.
- **A stop for room makes progress.** The drain asks each level's cache for
  the room its listing adds before it relights anything (`RoomFor`). A cache
  without it keeps the demand until its upkeep has published a table that
  holds it (`ProbeCache.Request`), and the drain waits for that upkeep before
  it returns, so the next drain meets the room and never the same refusal. A
  write that replaces a key the cache holds needs no room.
- **What a relight reads is fixed by order.** A batch reads the device's
  volume with the publish steps begun before it and no others. The worker
  takes a batch's answer, and begins its step, only at fixed points of its own
  order: once more than `RelightsAhead` batches wait, before a batch that
  traces, and as a pass ends. So a batch of a pass reads the steps of the
  batches accepted before it was begun, the same ones in every run, and each
  pass ends with the device showing every generation it accepted.

Within a pass a batch therefore reads the batches up to `RelightsAhead` behind
it as they stood before the pass, so the bounce crosses a pass a little more
slowly than it would if every batch read the one before it. What a cache's
reader finds changes only at a write, at a retention's start and at a clear
(`ProbeCache.Shown`). A retention hides every entry outside its box as it
starts, so no entry a drain listed disappears while the drain runs. A lockstep
drain's light is compared only over the same windows: a window that left and
returned can stand at another place (its placement keeps the camera in its
middle), and then the light differs where the windows differ.

**Lights a probe's centre tests.** A traced light is a candidate for a probe's
centre only where its reach covers a receiver the probe answers
(`ReachesProbeReceivers`). Among the candidates the nearest win, ties broken
by light index. Overflow counts only candidates dropped. A face light's reach
joins the local key, since the masks read it. The refill's count of landed
slots is exact, through one door (`NoteLanded`). Directional visibility stays
in both systems: the cascades answer near on-screen receivers, the probes
answer offscreen hits and bounce, and the two share caster identity and light
roles. The reservation charges the light masks at their bound and the camera
cache for every view and medium (`MaskBytesOf`).

**The bounds.** Besides those above: a listing's change walk is depth 12, 16
changes a cell; publish steps in flight are one for each batch landed and not
yet shown; a camera and medium sample is one a volume in flight, cut into jobs
of the frame allowance, each origin priced by its mode (`CameraSampleRays`);
the retained cache tables are two (writes and drains never grow the chain, the
upkeep publishes a growth or a retention only while no drain stands, a drain
never waits for room because the head keeps a place for every entry its older
table may still move in, and nothing is allocated under the gate); a hold of
the gate by the cache's upkeep spans `ProbeCache.StepSlots` slots, with what a
round retired reclaimed outside the gate; a light rank change rekeys the slots
of each level whose table changed, priced a unit a slot, and masks take the
volume's slots times `MostMaskWords`; a level's light table holds `MostLights`
lights, nearest the window first; the scene snapshot on the frame thread is
one copy of the static rows a build, paced by `PendingSceneInterval` and the
trace's progress; and the lighting capture on the frame thread takes the
lights and the sky's fixed texels at most once per `LightingInterval` unless a
converging frame asks.

---

[Decisions](README.md) · [The programme](../plans/rendering.md)

## The maths a screen shows is the engine's own formula tree

**A console that teaches the maths behind an exhibit shows the arithmetic the
engine runs, typeset from the one formula tree every reader lowers, never
hand-typed (the owner's request for the shape stations' learn panels).** Every
primitive's and blend's distance is one formula in `SdfFieldFormulas`, already
lowered to the evaluator's fixed point, the kernels' HLSL, the wide, dual and
affine readers. `SdfFormulaTypesetting` is one more lowering of the same tree,
to math markup: fractions, roots, absolute values, norms, scripts, `min` and
`max`, each operand a named term, the formula's local bindings written in
place for its equation and its helpers expanded into a step by step. The
catalogue lists its formulas through the generated `FormulaUses`, so a shape
or blend an author adds is typeset with no further work, and a change to a
formula changes what every screen shows in the same build.

Options weighed: hand-written TeX strings per exhibit (drift the moment a
formula changes, and a second statement of every formula); a typeset form
recorded at build time (a cache with nothing to gain over lowering at load,
since the tree is in memory); a dedicated maths glyph tier in the shaders (a
second text path). Lowering the tree once more and setting the result through
the surface text tier closes all three: one formula, one text path, and a
rule is a glyph quad.

The markup describes the arithmetic operand for operand, not the carriers'
rounding: the fixed reader's widening primitives (a segment parameter divided
once, a scaled ratio rounded once) read as the plain expression they compute.
A reader-only operand (a reciprocal only the kernels read) is that reader's
form of another and is not a term. The three nodes that stand for a loop the
language does not carry (the ellipse's root, the noises, a strand's search)
read as named functions. `FormulaTypesettingLawTests` holds every typeset
formula to well-formed markup that names every term it reads.

**A scrub reshapes without a bake where the mechanism allows it.** A
subject's size is its creation's `sizeBy`, scaled about `sizeAbout` so a
stand's exhibit grows about its own centre: the root matrix changes and
nothing bakes, so a scrub is live. A term that changes the contour itself (a
blend's smooth radius) needs a new mesh: `ShapeDocument.Smooth` binds state as
a position does, so each scrub step re-emits the creation and rebakes the
groups its blend sits in, and the formula's number follows at once.

## In-world devices and screens

**An engaged screen is the in-world screen, framed until it passes for an
emulator (the owner's ruling).** Engaging eases the seat camera onto the
screen and mattes the window to the screen's picture; no separate 2D image
stands in for it. Framed, the picture is source-exact: whole window pixels per
source row, no CRT treatment, post or bezel on those pixels, and the matte's
fill around it, so the window is indistinguishable from a desktop emulator.
Easing out fades the room (and a screen material's treatment) back in, which
is the reveal that the player was in the world all along. One per-view value,
the screen fidelity the ease drives, turns the treatment and post off, and the
root's own placement of the seat's view shows only the picture's part of it, so
no pass draws the source a second time. A 2D emulator view that cut to the
source after the ease was rejected: it was a separate image that could disagree
with the screen (it cropped lines the screen showed).

**A device is modelled at the size a person who used one expects, and its
screen glass is exactly its picture (the owner's ruling).** A screen row's half
extents are the source's pixels times the device's pixel pitch, the pitch
carrying the pixel aspect (a 4:3 tube for a 256 by 240 console gives 8:7), and
the bezel lies outside the glass. Because the camera alone sets how large the
glass appears, no object is ever resized for a window. Every device is shown at
its real size (the owner's ruling), the pitch the real one, so the glass is
exactly the picture. A small device reads by how it is displayed, never by
being enlarged: the debug world stands its handhelds on low plinths near the
walkway with an angled name placard, the way a museum shows a small object.

**A screen's look is an authored screen material, and its picture always fills
the face.** The engine's screen shading carries one display treatment, the
display's own pixel structure drawn over the picture (scanlines, subpixel
stripes, a vignette, a glint and a soft rounded edge), whose every term a
document's `screenMaterials` row authors and a screen row or creation face
names by id; a screen naming none shows its picture untreated. A CRT is the
standard package's `crt` material (`worlds/standard/skin.puck`), never an engine
value. No material insets or warps the picture: a device's glass is exactly its
picture, so a material is presentation alone and never moves the mapping a
pointer hit takes, and a bezel is the device's geometry round the face.

**A screen lit by external content keeps lighting the room live (the owner's
ruling), and captures complete anyway.** A desktop or camera screen's glow
follows its pixels; every capture frame discards and re-derives each retained
state that holds external content, so no unfilled pixel or light reaches a
capture and no capture waits on it.

**A body in a screen or a portal stands on its ground (the owner's ruling).**
The owner chose to plant them: bodies seen through a session screen or a
portal stand on their ground like local ones, at the cost of surface probes per
scene. A session scene's stamp source (`WorldSessionStampSource.StaticField`)
therefore answers the destination's query field, since an effector finds no
ground to plant on without one and holds its authored pose. Rejected: leaving
those scenes without a field, as they are today. The work is open in
[portals in play](../plans/portals-in-play.md#build-order), step 17.

**A screen on a boxy shape takes a cube projection (the owner's ruling).**
Beside the sphere the owner asked for, and the cylinder, a screen's projection
kinds include a cube projection for screens on boxy shapes. The
projection frame is evaluated on the renderer's exact hit, with the same
projection in fixed point for pointer input. The work is open in
[the screens packet](../plans/open-items.md#screens-on-curved-and-general-sdf-surfaces).

**Glass is a surface of its own after opaque visibility (the owner's ruling).**
A see-through shell, a window pane and a screen's front glass are drawn as
transparent surfaces over the opaque image, not painted fakes.

**Words on a part that follow state are a paint, not a screen and not
relief.** A slug's word, a score on a sheet or a label that tracks a cell is
lettering on a surface, so it is drawn as colour at the hit: a text paint,
whose glyph quads the host supplies each frame from the world's fonts and
state. Three options were weighed. A screen face with a text source already
drew state-bound text, but a screen is a display: it emits, it takes one of the
renderer's screen slots, and its frame did not ride a part's motion. A text run
is relief, so every changed word would bake. A paint is lit, shadowed and worn
as its surface is, rides its parent shape's motion as every parented paint
does, and changes by uploading a few hundred bytes. At the scale of a world in
which every sign, crate and counter may carry live words, the cost that matters
is that a change touches no program and no mesh. What it does not yet reach is
recorded with the open items: a text is the world's, not a body's, and the
slots are a fixed band.

### A screen is an identity; a slot is a cache entry

**A world declares any number of screens; a residency holds a slot for the ones
resident now.** A screen's identity is the authored index its material id
carries (`SdfProgramBuilder.MaxScreenIdentities` bounds the index's format, as
24 bits bound a draw index, never a count). A slot is one of the
`SdfProgramBuilder.MaxScreenSurfaces` rows every per-screen table holds
(surfaces, mappings, emission, decal descriptors, source images). Each frame the
residency settles which screens hold slots (`SdfWorldTables.SettleScreenSlots`):
a screen that shows a source or a glyph grid is wanted, the nearest to the
frame's first camera first when more are wanted than the slots hold, a screen
still wanted keeps the slot it held, and one no longer wanted gives it back. A
screen wanted past the slots holds none and shades as a screen with no source
until a nearer one leaves, so no author ever meets a capacity refusal. The
kernels read the identity-to-slot map from the tail of the mapping table
(`sdfScreenSlot`, one word an identity holding the slot plus one), so a released
screen reads zero and every table read goes through a slot it holds.
`sdf.screens.resident`, `.degraded`, `.claims` and `.releases`
(`SdfCadenceWork`) count the door's work.

**Every set of resident screens is one `UInt128` mask, walked by its set bits.**
The bound, emitting, sampled and changed slots are each one 128-bit mask over
`BitWords`, which the kernels read as a `uint4`, exactly as they read the light
mask. A screen lights as a face light of the lights table, so a tile's lit
screens are bits of its light mask
([the light walk](#a-pixel-walks-the-lights-that-reach-it-and-that-its-probes-see)). Per-frame work
follows the members, not the slots: the change watch compares only the slots
read now or at the last render, the emission reduction dispatches up to the
highest bound slot, and a light walk or tile visits set bits.

The options weighed, for a debug world that had used all 32 slots and an MMO
zone that authors hundreds or thousands of screens, portals and windows:

- *A wider fixed slot space (64, 128).* Rejected as the authored limit: the next
  door refuses again. Kept as the resident width, which is the GPU's shape.
- *Per-region programs, each with its own slots.* Rejected: a program per
  region multiplies residencies and their tables to dodge a count that only
  residency should decide, and a screen near a region's edge would still need
  two.
- *Per-tile screen lists on the GPU.* Rejected: the tile already carries light
  masks, and a list there is a second walk with its own bound, where one more
  mask word set walks with the light code it shares.
- *Identity and resident slot (chosen).* The material id keeps the identity, so
  no mesh bakes again when a screen comes or goes; the slot table and the masks
  stay one fixed GPU shape; and residency, which already decides what is drawn,
  decides which screens hold slots.

**The door's invariant.** A slot names at most one resident screen, no table is
read through a released slot, and no screen is refused for capacity.
`SettleScreenSlots` is the one writer of the map, its CPU twin and the resident
mask; every per-screen write resolves its slot through `SlotOfScreen` first, so
a write for a screen holding none lands nowhere; and a release zeroes the
screen's map word, clears the slot's bound flag and decal and forgets its cached
mapping before the slot can be claimed again. One residency packs its tables on
one thread at a time, so the door takes no lock.

**The glyph cells are a pool, not a run per slot.** A screen's glyph grid
claims a run of its grid's size from one cell pool (`GpuRangeAllocator`, the
one door that hands out runs), sized for `SdfWorldTables.MaxScreenDecalScreens`
full grids, so the decal buffer's bytes do not grow with the screen count.

**A closed door keeps its identity and nothing else.** A portal face's index is
assigned when its document composes (`WorldFaceCatalog`); while its door is shut
(`WorldPortalClosures`) its owner holds no session through it, so it shows no
picture, wants no slot and asks for no image
([portals in play](../plans/portals-in-play.md)).
## What the owner settled in the rendering research

The rendering research put the owner four questions about what the engine
does; no look value was among them (a look is an authored value over a
neutral engine default). The owner's rulings:

1. **How a shared product is named and trusted.** A local cache key computed
   from everything, a shared name from meaning, trust from a check at the
   receiver's own tolerance, and a local floor on every device
   ([engine design](engine-design.md#a-derived-product-is-a-cache-never-the-truth)).
2. **The memory caps.** 8 GB of GPU memory on the RTX 4070 and 4.5 GB on the
   RTX 2060, leaving room on each card for the rest of the desktop, and the
   Steam Deck's 10 GB for the process and the GPU together. Each is a cap on
   what is resident around the viewer, never on a world's size. It is the
   device's: two seats on one machine share it.
3. **Render scale.** Delegated to the lead, adjustable as feedback arrives.
   The frame bar is measured at a native render scale on every device, so
   meeting it says something about the engine. Render scale is an authored
   setting in each device's quality table, so authors and the standard
   package may lower it for players; that choice does not count as the
   engine meeting its bar.
4. **Who draws a world for a viewer that may not receive its data.** Three
   tiers, authored per portal or screen, and never per-observer server
   rendering (two hundred people watching thirty screens is six thousand
   renders):
   - **Published pictures, the floor.** The publishing world's host renders
     each declared camera once, for a declared audience, at an authored rate,
     and every observer receives the same image. It gives up parallax. This
     is built first.
   - **The visible part, with secrets withheld (the target for most cases).**
     The viewer is sent the part of the destination that can be seen through
     the opening from the region it can stand in, redacted cell by cell by the
     disclosure engine (card backs, not card faces; a hidden room left out),
     and its own GPU draws it with full perspective at no server cost. The new
     part is a visible set through a fixed opening from a region of eye
     positions, which a distance field can prove rather than estimate
     (`SdfFieldEvaluator.TryCertifiedLineOfSight`).
   - **Layered pictures, when the geometry itself is the secret.** The host
     renders the view once per opening as colour and depth in a few layers,
     and each viewer reprojects them to its own eye, which gives parallax;
     depth reveals only what a viewer could see by walking past.

   All three follow change: a destination is published again only when it
   changes, and a still view is a derived product keyed by its inputs.
5. **Vendor binaries.** The Agility SDK is an opt-in vendor package an
   author or release enables, and the redistributable WARP rides development
   and CI builds only; FSR 3.1
   (MIT) is the default optional upscaler; FSR 4 and XeSS are engine-optional
   on the hardware that runs each; DLSS is an opt-in vendor package, never an
   engine part ([the register](runtime-and-delivery.md#vendor-binaries)).

The detail budgets (one pixel of error for a level, one texel for a shadow
map) are the owner's recorded rulings: they stay the engine's defaults, and
an authored table may differ. A directional light with no authored angular
size is a point source; the standard package authors the soft edge it wants.
The size the bar is read at, the two topologies and the order of devices are
ruled, and sharpening stays ahead of bloom. Whether the simulation step may
run on a thread of its own is a design question the
[job system](../plans/engine-job-system.md) owns; it reaches the owner only if
the design it settles on adds latency for the world the player acts in.

## What the state-of-the-art audit found ahead, and what stays rejected

An audit of the renderer's algorithms against published and shipped practice
is the starting point for the next research round on these areas, so a round
does not re-derive it.

**Ahead of, or placed differently from, the shipped answers.**

- *Content-addressed deterministic derived products.* Identity is computed from
  inputs and a miss is derived again, so a cluster node or a mesh could be shared
  across worlds by name.
- *The dual-contouring core.* A regularised quadric error minimiser in the style
  of Trettner and Kobbelt, with measured simplification. The next steps are a
  per-vertex field certification and measuring each level against the field, not
  against a finer mesh.
- *Probe global illumination that is relit rather than retraced.* It is behind
  on angular payload and its fixed 144 ray directions.
- *Percentage-closer soft-shadow cascades*, cached under a moving sun.
- *Exact resolve inputs.* Motion vectors and history identity are exact, so the
  resolve infers neither.
- *The exact, certifiable field.* It can prove a sight line or a bound, and it is
  the one advantage the pipeline barely uses; the audit's amortisation findings
  (per-vertex probe visibility, a visibility brick cache, certified bake
  skipping, field-contoured levels) are all this advantage applied.

**Rejections that still hold.** Each keeps its reason in the register above or in
the plan that decided it; the audit reread them and found no reason to reopen one.

- ReSTIR GI and path tracing as a baseline.
- Lumen's final gather at the Steam Deck's bar.
- Voxel cone tracing.
- Dense radiance cascades, GIBS and SHaRC (watch).
- Virtual shadow maps (watch).
- Interpreting SDF programs in the frame
  ([the frame does not interpret SDF programs](#the-frame-does-not-interpret-sdf-programs)).
- Hardware variable-rate shading. Per-tile shading rate in the views pass is
  Puck's own and is authored per device row.
- Vendor upscalers as engine parts. They are opt-in packages, and generated
  frames do not count toward the rendered-frame bar (the owner's call).
