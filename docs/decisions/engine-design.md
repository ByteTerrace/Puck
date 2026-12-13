# Engine design decisions

Puck's design centers on validated documents, an authoritative simulation, and
separate presentation. These choices guide new work; the
[overview](../overview.md) introduces the resulting engine, and
[plans](../plans/README.md) describe proposed extensions.

## Documents describe content

The authored document is the primary content artifact. Authoring tools and
console operations produce the same document model. Content
changes pass through composition and whole-candidate validation before becoming
active. Accepted mutations can be recorded in a journal and replayed through
the normal apply path. Saving and recovery must preserve those semantics.

The running engine is the visual editor. Puck has no separate scene editor or
content-creation tool: selecting, placing, sculpting and inspecting happen
inside a live World, through its console, views and HUD, and produce the same
document an author could write by hand. A missing editing affordance is a
feature of the World, not a reason for a second application; the
[editor plan](../plans/editor.md) lists the ones still missing.

Prefer existing data and operations when they express a new feature clearly.
For example, a body can be controlled through permissions without classifying
its geometry as a player or NPC. An anchor describes a camera's pose, while a
rig describes how it frames a view. These are examples of separating independent
choices; they are not a prohibition on adding a justified type or document field.

The engine provides general mechanisms; game-specific names and policies belong
in authored content. Authority and admission rules must stay explicit when a
new opcode, document shape or addon interface is introduced.

## A document owns the paths it names

A world document is self-contained and movable. Every relative path it authors
resolves beside the document that authored it: an import, a
neighbour reference, an asset row's source, an addon module, a pipeline or
graph source, a probe track, a machine's content, and the window icon. A
document and the files it names therefore move together, whether they are
copied into a build's output, staged under a state directory, or saved
somewhere new.

The engine's own content is different. Fonts, shaders and probe kinds ship beside the executable and resolve there; the engine ships
no world, and a boot names the asset package it runs with `--world`. The two kinds of
lookup never share a resolver, and neither falls back to the other: a
document-relative path that is missing beside its document is refused, rather
than found by accident in the executable's directory.

A document read from somewhere other than a file, such as standard input, an
in-memory build or a wire delivery, has no directory. It can still name
absolute paths, but a relative one is refused by name at validation. A hosted
document a silo reads from its store takes the directory its host lays the
hosted documents out in, the silo document's `documentDirectory`, when the
silo names one; the same resolver then reads its relative paths beside it.

## Simulation and presentation have different contracts

Replay depends on a fixed code version, a world definition, and recorded inputs.
Simulation uses defined numeric semantics and reproducible random streams.
External observations must enter at an ordered, recorded boundary. Presentation
may interpolate and use floating-point arithmetic without changing authoritative
state. See the [architecture](../architecture/README.md) and
[Maths guide](../reference/maths.md) for implementation details.

A correction can intentionally change results across code versions. Update any
affected fixtures and replay expectations with evidence that the corrected
behavior remains reproducible. Do not preserve an incorrect result merely to
keep an old hash. Runtime versions that affect execution budgets, such as addon
fuel accounting, are part of the replay environment and need explicit control.

This register decides what presentation may do with a value. What of a world's
document presentation code may observe at all, and the transports that carry it,
is decided in
[the presentation view](runtime-and-delivery.md#the-presentation-view).

Rendering comparisons use suitable image tolerances and content checks;
pixel-for-pixel equality is not the default requirement across GPU backends.
Passing a comparison does not establish correctness without an independently
meaningful expected result. Audio mixes in fixed point for reproducible results; that mixing contract is
separate from presentation devices and their availability.

## Each machine runs to its own strengths

Presentation uses what the machine it runs on is good at (the owner's ruling).
A Steam Deck and a desktop with a discrete GPU each get the choices that suit
them, not one compromise both put up with. The simulation does not adapt:
the same document and input give the same state on every machine (above).

The engine chooses from measured capabilities, never from a list of device
names, so a machine it has never seen gets the right choices too. The facts it
reads include:

- the GPU's memory: unified with the host or discrete, and how much the host
  can write directly (`GpuMemoryProfile`);
- the display's pixel count, refresh rate and variable-refresh range (the
  present pacing policy);
- the CPU's core count and instruction set;
- measured frame time, which dynamic resolution already follows.

For example, a unified-memory APU such as the Steam Deck's writes GPU tables in
place where a discrete GPU stages them, and spends its four CPU cores sparingly
on presentation work. A discrete GPU on a high-refresh variable-refresh
display spends its headroom on frame rate.

Until initial development is done, no adaptation lowers quality. Every machine
runs the highest quality settings, and the adaptations above are how it reaches
its frame-rate bar there (the owner's ruling).

What "lowering quality" means (the owner confirmed it):
- **Identical on every machine:** the simulation and document content, and every
  light, shadow, global illumination, ambient occlusion and glass pass. No
  machine drops a pass or an effect, and nothing pops in or out.
- **A machine may adapt** anything that changes no visible geometry by more
  than one display pixel and adds no visible shimmer, lag, or change to
  lighting or readability: culling, memory paths, lossless merges, level of
  detail under the one-pixel rule, and update rates within their floors.
- **Anything visible beyond that is a lower tier.** If a machine can't hold its
  bar at the highest tier under this rule, the shortfall is a finding to fix,
  not a reason to redefine the tier.

What each tier below the highest means waits until the highest is settled, and
is worked out on the Steam Deck and the RTX 2060 machine themselves (the
owner's ruling).

Every adaptation stays visible and switchable, so its effect can be measured
and compared on each machine. The rendering decisions say what each lever does
([rendering](rendering.md)).

## Producers compose through explicit contracts

A screen consumes an image supplied by a producer. The renderer need not know
whether it came from an emulator, a camera, another view, or a shader pipeline.
A surface that participates in shared visibility needs additional contracts;
an image alone does not imply geometry or depth.

Vulkan and Direct3D 12 implement neutral GPU interfaces. Select the backend
when building the render host; a document must not silently combine live GPU
resources from different APIs. Cross-backend composition is not an admitted
shortcut around resource ownership. Hardware ray tracing likewise does not
replace the primary SDF traversal merely because a device supports it.

The earlier SDF-only scope is a description of the established world-rendering
path, not a restriction on the programmable pipeline foundation. General mesh
import, shared mesh/SDF visibility, and broader material authoring remain
proposals that no plan schedules yet ([the plans](../plans/README.md)); the
plan that takes one up updates the affected contracts when it lands.

The initial repeated-placement audio design also excluded a separate emitter
for every visual copy. A change to that choice needs a defined spatial-audio
and resource-budget contract rather than following the render instance count
implicitly.

## An actor is one type, and a grant names more than actors

Every surface that acts carries one identity type, `Principal` in
`Puck.Commands`: a console, a seat, an addon, a network peer, or the world's own
authored program. The command router stamps it, the submission wire and the
replay tape carry it, and a mutation admits against it, so no layer translates
one identity into another and no conversion can drift. Its default value names
no one: a dispatch that reaches a handler without an ingress door stamping it is
refused rather than treated as an anonymous caller. Only an ingress door mints a
principal; a handler reads the one its context carries.

A grant row can name more than an actor. A group holds rows its members reach,
and another world document holds rows the cross-document channel reads. Those
two never act, so they are not principals: a grant's holder is a separate type,
`Grantee` in the world schema, which is a principal, a group, or a document.
Because no acting surface accepts a grantee, a group or a document acting is a
type error rather than a run-time refusal.

## Configuration and operations remain discoverable

Durable configuration belongs in documents. Live operations belong in the
running application's command interface, available through the console and
process stdin/stdout. Launch flags select boot concerns such as the backend,
world and presentation mode; they do not replace a content authoring model.
No environment variable switches Puck; a run's diagnostics are flags, as the
[development guide](../development/contributing.md#configuration-and-diagnostics)
explains.

The intended authoring experience supports work within one session. A missing
in-session operation is a planned integration task, not evidence that an
underlying library is absent. The [reference-game design](../game/design.md)
and the [play programme](../plans/play.md) own that experience.

The owner's ruling: console commands are easy to author and compose for safe
operations, and a new one does not need C# work. A world document authors
them in its `commands` section from existing verbs: a namespaced name, help
text, typed parameters with defaults, and the console lines they expand to
([commands reference](../reference/commands.md#document-authored-commands)).
The console answers them beside the engine's verbs, in `help`, from a binding
row or wheel sector, and typed at any console, and `world.reload` changes them
with the document. Their safety is data rather than trust: an authored command
runs each line under its caller's own principal and session policy, calls only
what a binding may name (never an operator verb, never `quit`, never an
unbindable verb), never takes an engine verb's name, and runs on the
simulation tick its line applies on, so replay sees what its lines submitted.
A new C# verb is for an operation no composition of existing verbs can
express.

## One live world while the campaign runs

While the current engine campaign is in progress, the fresh debug world
([`debug.puck`](../../worlds/debug/debug.puck)), the gallery roots
(`worlds/gallery/`), the official world (`worlds/official/official.puck`) and
the labs (`worlds/debug/labs/`) are the live worlds; the World refuses a boot
with no `--world`, because the engine has no default world. The prior-art debug
world and its painting-wing destinations ([`garden.puck`](../../experimental/debug-world/garden.puck),
[`night.puck`](../../experimental/debug-world/night.puck)) moved into
`experimental/debug-world/`, while the shared packages (`worlds/standard/`,
`worlds/gallery/`, `worlds/games/`) and the shipped fonts, schemas and audio
assets live code reads stay live.

Every other world is quarantined in [`experimental/`](../../experimental/README.md),
each file at its repository path under that directory: the other shipped worlds
(the island, the courtyard, the games, the districts, the shards and the tools),
the asset packages that lived under the root `worlds/`, and every fixture world
under `tests/` (the parity world, the canary worlds, the counters workloads
other than the debug world's own, and the game, determinism and verdict
fixtures), with the laws, baselines and ledgers that existed only to boot or
test them. Engine code those worlds exercised stays live. The gates whose
fixtures moved (canaries, parity, determinism, the counters workloads other
than the debug world's, the qualification profile and the world baselines)
keep their verbs unrun, and no qualification call is planned: each is judged on
its merits, deleted if it pins greenfield work and kept with a live fixture if
it speeds work up. The
[open items](../plans/open-items.md#quarantined-gates) record what each covered.
One live canary remains, `tests/Puck.World.Canaries/self-update`, over the
debug world.
A quarantined world does not return (the owner's ruling): what it has that the
debug world lacks is ported into the debug world
([the port packet](../plans/open-items.md#port-the-experimental-worlds-missing-features)),
never built in place.

## The debug world is the engine's instrument

The owner's ruling: the debug world exists so that agents can steward the whole
engine, and it is also a world that is fun to play in. It is modelled so that
one walkthrough visits every visual and every interaction, indoors and in the
outdoor prototypes, and the replay system is shaped so that agents can drive
and repeat that walkthrough. Its debug tools (the rate range for the LoD and
rate tiers, the traversal course and the kinematics scope for position and
measurement, the watchdog, the fuzzer and the traversal bot) are part of the
instrument and are kept in working order like any other feature.

So the engine is judged whole. A sweep of the debug world reads every signal
the world produces (invariant violations, bot failures, the diagnostic
reports, scoped-replay verdicts, budgets, counters, frame times, memory, bake
and lighting stats, scenario verdicts and a capture tour at fixed poses) and
compares it with the previous sweep. Agents find the defects a walkthrough
shows before the owner does. Work is chosen from what the sweep shows red, and
changes in unrelated areas are batched on purpose, because one sweep verifies
them all and shows breakage in a partner system that a single-feature check
misses. A feature lands with a signal the sweep reads: chess, the portals and
typed input are the pattern, and a diegetic keyboard is planned. Changes are
isolated only where attribution is the point: a benchmark measured against a
baseline, a determinism or fixed-point change, and a regression hunt.

### The scripted walkthrough

The walkthrough is a scripted benchmark of finite length (the owner's ruling):
"a 'scripted walkthrough' that 'flexes' all of our components in a
deterministic/finite timeframe". Fixed poses and level-wide stills do not meet
it: four gallery stops left most exhibits unseen while visible defects were
the norm.

- **It is played as a player.** An authored controller-input program (stick
  deflection and button presses on exact ticks) drives the body through the
  same input path a pad uses: "'Real' input in the sense that a controller
  drives the player through things instead of it being a simplistic character
  camera". The route is seen in first person, which keeps the avatar's own
  defects out of every other capture.
- **It visits everything.** The route is split into segments, each starting
  from a declared spawn point and ending with an arrival check, so a world edit
  breaks one segment and reports it off course. Coverage is derived from the
  document: an exhibit, place or interaction is either visited or reported as
  unvisited by name.
- **Each exhibit is judged against its plaque.** A close capture of each
  exhibit sits beside the plaque's description of what to look for, together
  with the exhibit's mechanical signals (mesh audit, bake refusals, rule
  failures). The judgement is against intent, never against an older capture.
- **One run answers several questions:** frame times per segment, the captures
  and signals above, and an end-state hash that two runs must share.
- **Creations get an inspection pass.** The owner asked for a way of "walking
  through" the avatar and every other model: each authored creation is put
  through its real motion in the avatar studio's fixed multi-view layouts,
  with stills and presented bursts, and a creation the pass does not cover is
  reported by name.

The route is authored `.puck` data in `worlds/debug`, run through the sweep;
it adds no standalone runner.

## A portal is a plane a body passes through

A door fires when the body's origin passes through its glass, from the side the
glass faces and within the opening. The test is swept, so no speed tunnels past
it. A door does not fire when the body enters a band in front of the glass.
While a body stands in a door's opening, contact with this world's geometry
behind the glass is ignored, so a door laid on solid ground lets a body walk
onto it and drop through, and a door on a wall lets a body walk into it. The
crossing then maps the body through the pair's isometry: it comes out just
through the counterpart's glass, moving as it went in. Every door follows this
rule, a door onto another world as much as a pair standing in one world.

A pair standing in one world carries the body in place rather than
transferring it. The body keeps its index and state. Its every point and
direction, its previous position included, moves through the isometry, and
presentation carries what it latched the same way, so the crossing reads as
continuous motion, never a teleport. A body straddling a door is drawn on both
sides of it, each copy clipped by its own glass, and a chase camera whose boom
reaches through a door's glass stands past the counterpart's glass, looking
back through it at the body.

Why: a door that fires early moves the body, and the camera that follows it,
to the far side before it has reached the glass. A floor door also needs the
ground under it to give way, or a falling body stops on it in the same step it
passes through.

**Players place doors in play, onto any world, and a door may move (the
owner's ruling).** A door is not only an authored placement: a rule can open
one where a player aims, as a pair within one world or onto another world or
zone, and a door can ride a moving body or part, with crossings swept against
the door's motion as well as the body's. Attacks cross a door as bodies do:
a projectile is a body, and a query that follows a ray (a hit test, a line of
sight, a beam) follows it through the door. Where doors may open, how many,
for how long and who may pass are each game's rules, authored, never the
engine's ([portals in play](../plans/portals-in-play.md)).

## The engine has no reference body size

A world's length unit is the metre, and content is authored at the size the
real thing has: a handheld console is its real millimetres, a door its real
height. An avatar is content too, authored at whatever size its author chose.
The standard's default character stands 2.06 m in a power suit and 1.68 m in
its unsuited form. The engine holds no scale
derived from an avatar's proportions and no notion of a "normal" body:
movement, reach, camera framing and engagement read each body's own authored
or current size. A world that wants an object to read well in a body's hands
authors that body at a matching size, for example the unsuited form,
rather than rescaling the object.

Why: the owner's ruling. The standard's sizes follow the owner's choices
for the default character, which are an author's choices and not the engine's.

## The engine is generic

No one feature's, world's or game's look or vocabulary enters an engine
contract: core design tokens, enums, schema names and defaults, default shader
paths, or engine prose (the owner's ruling). A feature's look is that feature's
material, style or skin, opted into where it is used, and the engine's own
default is neutral and complete. [The UI decisions](ui.md#a-neutral-design-language)
hold how the overlay theme stays neutral and why a screen shows its picture
plainly; as built:

- **The overlay theme.** The core tokens of the `theme` section name purposes
  (surfaces, scrims, rules, text, accent, status; spacing, radii, type sizes,
  stroke, motion). Each component's geometry, opacities and recipe (the keycap's
  badge and its latched toggle's march, the glow, the console's echo color, the
  bar, cursor, wheel, toast and HUD chrome) is its style under `theme.styles`,
  which takes a core role or its own color. A document that authors no theme
  draws the engine's neutral `WorldThemeSection.Default`; the debug world's look
  is an authored skin (`worlds/standard/skin.puck`). No document refuses a translucent
  scrim: a player's high-contrast preference (`world.theme contrast high`)
  raises every scrim to a near-opaque backplate.
- **Screens.** A screen shows its picture as its source made it, filling its
  authored face; a CRT's bezel, scanlines and grille are the `Crt` screen
  material a row opts into, and a pointer hit maps through that bezel only on
  such a screen. The owner approved the change of look this made to every
  screen that is not a tube.

Why: a default that carries one game's look is a cost every other game pays to
undo, and a token named after a feature cannot be retuned without that
feature's vocabulary.

A ledge climb or a turn around a wall comes from the body's contact and motion
programs (the owner's ruling). The standard selects which surfaces the body
can hold and which contact queries its actions aim at. The engine proves the
destination and sweeps the authored motion. [Motion primitives](../reference/physics.md#the-motion-program-core-motion)

## Combat is world content on generic queries, fields and input

- **The engine stays generic.** Spatial queries, named physical regions, input
  history and state projections are engine mechanisms. Elements, vitality,
  statuses, abilities, recipes, art and the faerie's reactions are world
  content, authored as states and tags, never engine enums.
- **Pairs are found by a bounded spatial query.** `WorldInteraction`'s `Distance` kind
  runs over `FixedSpatialNeighborhood` and replaces the Cartesian scan; targeting
  and area effects reuse the same compiled query. An author bounds the
  candidates inspected and the results kept separately, and may ask for the
  nearest K; omitting K keeps every result in range. A query is resolved
  completely before any effect fires. A source whose neighbourhood exceeds its
  bound is refused visibly and applies nothing, never a silent sample.
  Membership, poses and generations are frozen per interaction row; recipients
  are ordered by exact squared distance, then by stable handle; a body never
  pairs with itself. Every inspected candidate is charged, exclusions included.
- **A world holds several physical field regions.** Each named topology is its
  own lattice with its own origin, cells, cadence, fields and reactions;
  reactions stay local to their region. Region and field identity are carried
  through snapshots, primers, checkpoints, hashes and replay. Limits are budgets
  of cells, fields, bytes and work across all regions, not a fixed count of
  topologies tied to the render pool; a surface is never silently omitted.
- **Action input uses the landed wire.** The 32-axis, 64-button, 64-register
  intent is enough. What action combat lacks is ordered press and release
  events and input history, steps C3 to C6 of the
  [input-channels decision](input-channels.md). A short tap is an ordered event,
  never a stretched held bit. Pad and keyboard drive the same semantic actions.
- **Prediction is new work and is proved before scale.** Two clients on one
  authority come first: acknowledged inputs, and speculative local movement and
  action timing replayed on correction, while hits and statuses stay
  authoritative. Interest management extends the existing disclosure with
  indexed entity and field subscriptions.
- **Costs are measured, never ledgered.** Admission charges what the
  implementation bounds; frame-time claims come from quiet-machine readings.

## Weather is a region's composition of generic pieces

Rain, snow, sand, ash and embers are world recipes; no weather or
element word enters an engine contract.

- **Weather is regional.** It extends the combat decision's named physical
  regions with presentation projections: a bounded domain, state bindings,
  fields, sources and blockers, emitters, media, coatings and audio. A storm
  over one region leaves its neighbour clear; sealed regions exchange nothing,
  and open regions exchange in a stable order, once per exchange.
- **Seed disclosure is the author's policy.** The owner rules that seed data is
  often a public game feature. A public region row's initial value and paint
  reach every observer unchanged; a restricted row and its seed data reach only
  recipients admitted by its live visibility policy. Reactions cross only when
  all their field and state dependencies are readable. A projection neither
  leaks forbidden seeds nor replaces permitted seeds with neutral values.
- **Authority never reads an image.** Accumulation, tracks, melting and
  conversions are fixed-point fields and reactions, persisted through
  snapshots, checkpoints and replay, advancing at their authored cadence
  whether or not anyone looks. GPU collisions, particle density, wall time and
  camera count never feed simulation.
- **Matter moves through extended reactions, not engine operations.** Same-cell
  field operands, bounded transfers and directional flux let a world author
  melting, freezing, wind transport, wet cohesion and sand turning to glass;
  the engine has no melt or vitrify operation. Exposure for simulation comes
  from authored masks or bounded fixed queries, never GPU depth.
- **Cover accumulates on supported surfaces** with a stable support identity,
  so stacked floors, roofs, plinths and ledges each hold their own. Shelter
  stops new influx; retained cover persists until it melts, dries, drains or is
  cleared. Grounded bodies stamp tracks in stable order, and depth slows travel
  through an authored resistance, with no snow or sand branch in the body
  integrator.
- **Particles are shared presentation state.** A particle whose motion has a
  closed form (a steady drift, a ballistic arc) is generated, never stored: its
  place is a function of its emitter's seed, its index and the presented tick,
  so any number of views draw it for no bytes and no step, and every machine
  draws the same one. Only motion that integrates a sampled field or answers a
  collision keeps a region-owned GPU pool, stepped once per presentation step
  for every view, sized by machine byte and work budgets rather than fixed
  caps, and reset by explicit emitter generation, never by a view's history.
  Both draw as analytic streaks and points after the opaque resolve, outside
  the opaque history, into one particle light the composite adds, and compose
  by depth with glass (behind the pane refracted, in front after its
  reflection) and with regional media through shared depth segments. Exposure
  applies once at the viewing camera and bloom once at each direct endpoint.
- **Shelter is a depth entry of the world's shadow solution**, drawn along the
  way the landing field falls rather than a light's: everything the frame
  draws, glass and moving bodies included, over a box about each view's
  anchor, kept by rectangles as a light's entries are. One layer answers the
  falling particle, the coating (`surface.sheltered`) and the listener
  (`listener.sheltered`), so presentation asks the question once, and slanted
  rain reaches under an eave exactly as far as it falls. Where a particle
  lands is a different question, answered by each view's own depth: the
  particle walks its path back across the surface its pixel shows. The map
  keeps the ground's heights (`WorldGroundHeights`): a map asks for heights,
  not shelter.
- **Coatings** project retained regional state onto materials before lighting:
  wetness, deposits, roughness and normals, with puddles from fields and
  authored basin masks. A coating is an input to a material's authored shading
  program, never a fixed layer table: regional state reaches the program
  through its lanes and parameters, so a region's wetness and deposits and a
  terrain's slope and altitude bands are one mechanism, the program
  ([authored shading](rendering.md#authored-shading)). A program reads the
  surface's mean curvature, which the surface pass derives from the baked
  normals; it describes the baked normal field, so a ridge or gully finer than
  the bake's cell contributes none.

## A collider follows the drawn solid

A placement collides as the solid it draws, not as a bound around it. A
circular cylinder collides as its surface. A Box collides as an inner box plus
its authored `rounding`, the radius the renderer draws, and as a sharp box
where its document rounds nothing. A shape with no exact contact gets a
conservative one that lies inside the drawn solid, never outside it: a body may
sink a hair into a surface it can't resolve exactly, but it never stands on air.
How a walker climbs an edge is decided by its step height, not by the contact
normal a corner happens to produce. The colliders diagnostic therefore has no
allowance for a bound: a collider outside its drawn solid is a finding.

The rule is the same on every face: exact where the vocabulary can express the
solid, inside it otherwise, never outside. Walls and ceilings get no exception.
Relief is no exception either: a creation whose `noise` displaces its drawn
surface collides as a field collider over the same fixed-point program the
bake's field reads. Contact must place a body on the rock that is drawn rather
than on the smooth masses under it. The current gradient quotient is a local
estimate; conservative distance, composed bounds and degenerate gradients
remain [open work](../plans/open-items.md#certified-field-contact).
A creation may instead collide as its contact shapes' hard union
(`contact: Shapes`): a smooth union only adds to the drawn solid, so each
primitive collider stays inside the fillet the blend draws, and a large organic
creation a body walks (the gallery's tree) pays analytic contact instead of a
field solve. Relief, deformations and other blends still collide as drawn.
The chase camera clears against the drawn field, not the colliders, so an inset
wall collider can't make the camera clip. The fix for an approximation is an
exact contact, such as the exact chamfered-box and rimmed-cylinder colliders,
and a diagnostic names any collider surface off the drawn one red. The owner
confirmed this.

Why: the owner's ruling. Bodies floating at the round dais and at box corners
were visible flaws.

## A net is a node grid the authority steps, drawn by displacing one rest mesh

A rope net (a climbing net, a rope bridge, a hammock, a cargo net, a banner, a
sail) is a placement's `net` facet (`WorldPlacementNet`), never a creation of
its own kind. The authority keeps a coarse grid of point masses over a
parallelogram in the row's frame (`FixedNet`) and steps it in fixed point after
the tick's bodies move, in small slices of the step: gravity, the mass and
weight of the bodies holding it at their holds' anchors, the nodes pushed out of
the capsules leaning on it, one compliant pass over every strand's cap a slice
(`FixedTetherConstraint.SolvePair`, a rope that may go slack but stretches only
as its stiffness allows), and a hold of every node within its reach of rest
(`FixedTetherConstraint.Solve`). A body holding the net presses it only through
that load: its hold keeps it its standoff from the face it rides, so letting
its volumes push the nodes as well would ratchet the face away a tick at a time
until the nodes met their reach, whatever the body weighed. A net whose touch
stays the same sleeps, held or not, and its step costs nothing. Bodies meet
its strands, not a sheet, so its mesh is real: a body narrower than an opening
passes through, brushing aside a strand it touches (a push only moves strands
across the net's plane, never along it, so leaning never spreads them), and a
hold takes the net through a sheet over its cells only for a body too wide for
its opening. Its nodes ride the population's
checkpoint and the authoritative hash (`WorldNets`), reach every client on the
snapshot (`WorldSnapshot.Nets`), and collide as a sheet of thin rounded boxes
over its cells, posed every tick in the analytic provider's live set. A body
holding it rides its movement under the anchor, as a body standing on a carrier
rides the carrier. Presentation draws the row's creation baked once at rest and
moves every vertex by the bilinear blend of its cell's node offsets
(`SdfSheetDisplacement`, `sdfMeshSheetDisplaced`), the same displaced-vertex
path a height field takes, so a net that moves rebuilds no program and keys no
mesh.

Options weighed: a creation rebaked from the nodes (a bake a tick, refused on
cost); a skinned rig with a slot per node (hundreds of slots for one panel, and
a rig that moves without the authority's say); the field lattice's reaction
stepper (its values are scalars per cell and its reactions diffuse; a strand
cap couples two cells' vectors, which no reaction expresses, so the net keeps
the lattice's shape, a kernel of its own beside the population whose state the
checkpoint carries and whose changed values a snapshot delivers, without its
stepper); per-strand rigid bodies (a solver island of hundreds of capsules). The reach bound is what keeps the drawn box and the
collider sheet honest without measuring the nodes: every reader widens by it.

Why: the owner asked for the toybox's lattice to read and behave as rope
netting that bodies climb, cheap, deterministic and general enough for rope
bridges, hammocks, cargo nets, banners and sails.

## Where the physics stands against the state of the art

An audit of Puck's algorithms against published and shipped practice
placed the rigid solver, a Box2D v3 soft step, and field contact ahead on
exactness: contact against the exact field is fixed-point, so a result is the
same on every machine and thread count. It found two gaps that are open work,
neither a decision: the solve is single-threaded (graph-coloured parallel solve),
and there is no joint constraint ([the rigid-bodies packet](../plans/open-items.md#rigid-bodies-and-physics)).

## A box is sharp unless its document rounds it

A `Box` draws and collides with sharp edges; a fillet is the shape's authored
`rounding`, the same facet a prism or cylinder takes, clamped by the smallest
half-extent. No primitive carries a rounding of its own.

Why: a fillet built into every box (4% of its smallest half-extent) was
sub-cell relief on nearly every box a world is built from (6 mm on a 0.3 m
wall or slab, 5 mm on a stair tread, under the bake's 15 mm floor and far under
its 40 to 130 mm cells on a union), so it never read as rounding and showed
only as the contour's failures around it: a union of touching boxes carried a
V-groove along every seam two fillets met at and a crevice inside the union
wherever such a seam met a third face (two treads against a wall, two slabs
under a strip), and the contour drew holes, flipped slivers and turned normals
there. The authoring rule says never to sculpt relief finer than the cell, and
the standard is authored, never baked into a primitive
([AGENTS.md](../../AGENTS.md#how-the-engine-is-built)). A box an author wants soft
takes `rounding`; touching boxes meet as one solid.

## A scaled primitive keeps its authored surface, at a true distance

A primitive under a non-uniform scale keeps the zero set its author wrote, and
the engine owes it a true distance. Three answers were weighed for a primitive
whose scaled field is only a distance bound: iterate to an exact distance,
change the zero set to one whose distance is easy, or refuse such scales at
authoring. The second changes the shape the author asked for and the third
forces authors back to assemblies of shapes, so both are rejected (the lead's
ruling under "the proper fix is always preferred"; it is engineering, not a
look).

- **Exact where a closed form exists.** Box extents, an elliptical cylinder, a
  torus scaled equally in X and Z, and every regular polygon as its scaled
  convex polygon already lower to exact fields (`SdfSolidGeometry`).
- **A capsule's X and Z scales are its section's radii** (the lead's ruling).
  A capsule scaled apart in X and Z has an elliptical section and half-ellipsoid
  ends whose Y radius is the geometric mean of the two
  (`SdfSolidGeometry.CapsuleRadii`), which is the round capsule when they are
  equal. The unit capsule under a stretch, whose ends grow with the segment's
  scale, was never a capsule an author asked for, so this defines the surface
  rather than replacing one. It lowers to its segment elongating the
  exponent-2 superellipsoid, so it reads the ellipsoid's distance and takes the
  ellipsoid's solve when that lands: until then a bound with the gauge's gain,
  admitted by contact.
- **A bounded closest-point solve elsewhere**, with its answer certified: an
  enclosing interval and a residual bound, interior points and axis and centre
  degeneracies included. A fixed iteration count alone certifies nothing.
- **The conservative bound stays only as a broad-phase and pruning answer.**
  Where offsets, blends and a cutter's quality depend on distance, they read
  the distance.
- **Contact reads the same lowering** in fixed point, so a scaled solid
  collides as it draws
  ([a collider follows the drawn solid](#a-collider-follows-the-drawn-solid)).

The enforcement is the primitive builder and the evaluator contract it shares
with the kernels, never a gallery exception. Until a primitive has its solve,
`puck creation shape` reports its gain as a bound, the fixed-point evaluator
refuses it for solid contact, and a cutter so scaled can fray the surface it
cuts. The [rendering plan](../plans/rendering.md) holds the work
and its check.

## A relief's mask scales its displacement and adds no surface

Relief moves authored ground by up to its amplitude, so anything placed
against an analytic surface (a lake's bowl, a pool, a glacier's cradle) would
sink or float. A relief record (`noise`) carries `masks`: a list of regions,
each drawn with ordinary shapes evaluated only to measure distance, which add
no surface, take no material and are never part of the composed solid.

| Member | Meaning | Default |
|---|---|---|
| `shapes` | The region: shapes in the creation's frame, joined by hard union (a box, a sphere, an ellipsoid, a superellipsoid, a capsule or a plane) | required, at least one |
| `fade` | The width of the band, in creation units, over which the weight moves from `inside` to `outside` | required, above 0 |
| `start` | Where the band starts, as a distance from the region's surface; negative starts it inside | 0 |
| `inside` | The weight on and inside the region | 0 |
| `outside` | The weight past the band | 1 |

At a point whose distance to the region is `m`, an entry's weight is
`inside + (outside - inside) * smoothstep(start, start + fade, m)`, and the
displacement is multiplied by the product of every entry's weight. `inside` and
`outside` lie in [0, 1], so a mask only reduces relief. A mask (`inside: 0`), a
fade (`inside` between 0 and 1) and relief only in a region (`inside: 1,
outside: 0`) are one mechanism; there is no flatten op, since a flat pad is
geometry the author adds and masks over the same region. The mask is compiled
in the row form ([the design](../plans/terrain-pass/relief-mask-design.md#the-row-form)):
a short run of data rows directly before its relief (`SdfOp.ReliefRow`,
`SdfReliefMask`, `SdfProgram.DecodeReliefRuns`, `CreationStampEmitter.ReliefMasks`).

What stays exact, each behind its door (the header of
`SdfProgram.ReliefRows.cs` names them):

1. The weight is in [0, 1], so a masked relief's reach is at most its amplitude
   and every channel that reads reach as amplitude stays sound (`SdfReliefBand`).
2. A run belongs to the relief that reads it: a row stands only in a run closed
   by its relief, sharing one instruction owner, so no reset, scope edge or
   instance boundary falls inside a run (`SdfProgram.DecodeReliefRuns`;
   `SdfFieldProjection` carries each relief's decoded masks directly as an
   operand).
3. A row adds nothing to the composed field: it is its own op, and each stream
   walker has a do-nothing arm for it.
4. Contact and drawing read one masked field, through the same primitive
   functions in both readers, with each band on grids both carriers hold
   exactly.
5. The step bound includes the bands' slopes: the relief adds
   `|a| · (L + Σ slopeₖ)` to its scope's bound
   (`SdfNoiseDisplacement.MaskedSlope`), a mask's slope being
   `1.5 · |outside − inside| / fade` times the regions' stretch
   (`SdfReliefMask.Slope`); `CreationNoiseDocument.StepFactor` reports the same
   formula.

Wherever `inside` is 0 the relief's term is exactly zero on and inside the
region, so a carve that is also its own mask region keeps its authored surface:
bit-exact in the fixed-point contact field and within float rounding in the
bake's samples, the drawn floor within the bake's error. A carve mask stays one
sheet when `fade ≥ (9/8) · |a| · |outside - inside|`, since the smoothstep's
largest ratio of rise to depth is 9/8; the standard `terrainCarveMask` defaults
its fade to twice the relief's amplitude, and the mesh audit flags a sliver
narrower than that, as guidance rather than a refusal.

A relief after a point operation with no global continuous derivative bound
(a repeat whose cells jump at their seams, a reach-dependent warp) is refused,
the program naming the operation (`SdfProgram.AnalyzeReliefPointFactors`), and
the `puck.sdf.v1` door refuses a `noiseDisplace` or `cellDisplace` that follows
a `cellJitter` with no `reset` between them (`SdfRefusal.ReliefAfterFold`).
Letting a relief follow a fold needs a marcher and a bake that handle a seam's
jump explicitly, with the relief charged inside each cell through the prefix's
scale; nothing designs that yet, and it waits on a world that wants repeated
relieved content, which a relief under its own reset already serves. The open
mask work is in [the terrain pass](../plans/terrain-pass.md#open-order-of-work).

## The creation library is this repository

The owner asked whether open 3D libraries could inspire Puck, ruled "Research,
no copying", and answered the research: "An open library is the goal ONLY in
the sense that our entire repo is open source and we plan to share with
everyone." So the library is the standard package (`worlds/standard/`) and the
worlds beside it, which any author imports, overrides by id or replaces. No
library service, hosted index, library world or federated catalogue is a goal.

What follows from it is ordinary standard-package work, proved in the debug
world: families with declared controls, presets and measured extents, a shared
role table for restyling, named frames for composition, and the compiler
recording which template and arguments produced a creation
([author leaks to the standard](../plans/open-items.md#author-leaks-to-the-standard)).
Two facts the research established hold whatever is built: two worlds that
expand one standard template with the same arguments embed byte-identical
pins, and an unknown member written inside a creation document enters its pin,
so anything an author writes about a creation travels in its identified bytes.

Licensing, attribution, sale, AI-use marks and likenesses are the author's
business and never an engine vocabulary, check or credits derivation
(AGENTS.md, "Authors rule"); a value that is scarce and sold settles at the
settlement door like any other
([worlds and federation](worlds-and-federation.md#scarce-value-settles-at-one-door-per-domain)).

What would reopen the question is creations crossing between parties: a second
package authored outside this repository that imports the standard, or a world
that discloses prototypes to a recipient it does not run. The mechanisms that
case needs are named so the step is short when it arrives, and none is
scheduled: `import` by identity as well as by path, content addressed
independently of its host, a library served under "a content pin grants no
access", and an arriving creation priced against the receiving world's budget
by the receiver's own measurement, never a shipped number.

A creation generator is a Puck module, never C# (the owner's ruling): the
engine keeps no C# content seam, so the C# sculpt registry is deleted
([beside the queue](../plans/open-items.md#beside-the-queue)).

## A field formula lowers once per carrier

The field's shared formulas (`SdfFieldFormulas`, in the closed expression
language of `SdfFormula`) are one tree that every reader of the field
evaluates over its own number system: fixed point for the query evaluator,
floats for the kernels, double lanes for the wide reader, duals (a value with
its derivatives) for gradients, and next intervals for bounds and jets for
curvature. Each number system is a carrier: the tree is rendered over the
carrier's types and functions, as a rename of the fixed reader's text where the
carrier's operations keep the fixed carriers' names, or through a library of
rules where a node needs one (a dual's chain rule, its activity analysis). A
new evaluation of the field is a new carrier, never a hand-written copy of the
formulas, and one carrier class serves every target that evaluates over it:
the bake kernel's `SdfDual` and the evaluator's `FixedGradient` come from one
dual emitter. A CPU answer that stands in for a kernel's (an offline bake, a
replay's oracle) evaluates over the carrier the kernel does: the bake's
gradients over duals (`SdfMeshCpuField`), with a stencil only where the
fixed-point dual has no rule, since a stencil's spacing and the carrier's
2⁻¹⁶ steps put an error into the oracle that the kernel does not have.

Options weighed: a generic method per formula over operator interfaces would
emit one body, but a guard means something different per carrier (a lane mask
selects, an interval joins both branches, a bool returns), a constant operand
would be lifted into the carrier on every call, and the fixed reader's code
would rest on the JIT specialising every instantiation. Rendering per carrier
keeps every reader monomorphic with its constants plain, at one emitter branch
per carrier class.

## A bake samples only what its field leaves undecided

The mesh bake asks the GPU for a sample only where neither a measured value
nor the field's own proof already answers it. An edge's crossing is a Newton
landing over dual trials, each walk returning the value and its gradient, kept
inside the bracket the edge's signs give and cut in thirds where Newton cannot
be trusted, so one walk places a smooth crossing and carries its normal. A
material point is not sampled where the group's geometry closes over one
material or a box walk of its CPU field proves the box reads one. A grid block
is not sampled where its enclosure clears the band.

Options weighed. Bisection with two trials a round guarantees a bracket of the
tolerance but spends six value walks a root and a seventh for the gradient;
Newton alone converges quadratically but lands anywhere a kink sends it. The
safeguarded hybrid keeps the bracket and accepts a landing only by an error
two trials prove (their secant agrees with their slopes) or by a step under
the tolerance, so a kink costs a round, never a crossing off the surface.
Reading the material in the crossing walk was weighed and left: a crossing is
not one of the points the material cut samples, so it would cost every dual
walk material tracking and spare no sample. Bounding the refinement's fine
samples at the grid's band was left too: only a sixth of them lie past it on
the default character's mech suit, and a sparse final lattice that never lays out a block proved off the
surface is the structural answer.

## A derived product is a cache, never the truth

A baked mesh, an irradiance volume, a compiled shader or any other product
derived from a document and the engine's code may be built ahead of time and
shipped with a package (`world prepare`, the deploy) or served by its identity,
so a fresh machine draws its first frame without deriving everything itself.
Every such product is only a shortcut to a result the engine can always derive
again:

- Its identity is computed from its inputs, the code that derives it included,
  at the moment it is needed. The code is the code the derivation runs, read
  from the build (for the mesh bake, the methods its call graph reaches and its
  kernels' bytecode), never a whole assembly's or a checkout's identity, so an
  edit elsewhere keeps the product. Nothing records an expected identity to compare
  against, so there is no step that accepts a new one: a change to the deriving
  code invalidates what it changes, and the cost is a derivation.
- A missing, stale or corrupt product is derived again and counted, never
  refused. No test, CI step, review or gate compares against a shipped product,
  and no change waits on one.
- Products are never committed. The pipeline builds them from the same commit
  as the code that reads them, into git-ignored caches or the deploy.
- Deleting every cache is always safe and yields the same picture, only
  slower. Counters show hits, misses and derivation time, as evidence for a
  performance decision, never as a gate.

The walk that names the deriving code is a derivation of its own, so it follows
the same rule. `CodeIdentity` (`src/Puck.Assets`) is the one door every product's
code identity passes through: the mesh bake and its stages, the compiled world's
chunks, the compile cache, the composition layers and `DerivedBytes`. It
remembers each walk's hash beside the module version of every assembly the walk
read, and the entry stands only while each of those assemblies still carries
that version. Builds with the same roots and assemblies share a record across
directories. A hot-reloaded process walks to find which types an applied
update touches, including the types behind marked boundaries.

`CodeIdentityBoundaryAttribute` marks infrastructure such as a job queue. A
scheduling boundary decides when work runs. The derivation decides whether the
work is still current, handles faults, and passes its callbacks from code the
main walk reaches. `CodeClosure` follows marked bodies in a shadow walk and
folds a hidden dependency into the identity unless that walk has a neutrality
reason for it. A reason can cover a whole type or namespace that only measures
or admits work. For mixed types, cite the exact neutral members. The World
reports each unlisted member once per process with its reachability chain,
including when it reads a remembered identity. The conservative identity can
cost a cache miss and the product derives again.

Why: the owner's ruling. Shipped bake products are acceptable so long as Puck
never again becomes a slave to a recorded artifact, as it did with the deleted
ledgers and the bake derivation fingerprint.

A product that leaves the machine that made it carries a second name beside its
local key (the owner's ruling, tracked in [iteration](../plans/iteration.md)).
The local key stays as above, computed from everything including the deriving
code. The shared name says what the product means: its source program, its
authored parameters, and a format version that covers what the bytes mean, not
only their layout. No one bumps it by hand; the decoder refuses a format it
does not know. A received or retained product is trusted only after the
receiver checks it against the analytic source at the tolerance and coverage
the receiver needs, over every attribute it carries, and an inconclusive check
means the receiver derives it. So a baker patch does not invalidate every
shared product, and a producer cannot pass a loose one. Fetching only shortens
a wait: every device keeps a local floor bake, because a miss is always derived
again.

The AGB BIOS and Rust addon guests follow the same rule. LLVM (`clang` and
`ld.lld`) and Rust with `wasm32-unknown-unknown` are machine requirements,
installed at pinned versions in CI; see [machine setup](../development/contributing.md#setting-up-a-machine).
`AgbFirmwareCompiler` and `WasmGuestBuild` use the shared `DerivedBytes` counted
cache. Keys include source contents, build options, compiler identity and the
reachable deriving code. No image or module output is committed, and an old
`dist` file cannot bypass source derivation.

`world prepare` and player publishing prewarm the same store. Shipping entries
carry compiler provenance keyed by the current sources and deriving code; the
player verifies content-addressed bytes without discovering a compiler. A cache
miss derives with the installed tools, and a missing tool is a named refusal
with the setup link. Prewarming is a shipping operation, never a repository
exception or an output-comparison gate.

**Baked meshes ship to players from a GPU producer.** A player build carries
its mesh store prewarmed, produced by a machine with a GPU (the lead machine
until CI has a GPU runner) and released by the pipeline as a cache set named
by the mesh bake identity ([the player channel](runtime-and-delivery.md#the-player-channel)).
A miss is derived locally like any other, and deployment never waits on a
producer. WARP and the fixed-point CPU audit are not substitutes for that GPU
product. The store keeps a bake's intermediates (stage checkpoints and sample
sets) in their own directory under their own bound, so a producer's bakes never
evict finished meshes and a shipped store holds meshes alone. A read-only
package cache ahead of the user's store, holding only the entries a package
uses, is the later shape ([the rendering plan](../plans/rendering.md));
today an installed version reads and fills the store inside its own version
directory.
Mesh derivation and drawing have separate owners. `SdfMeshPathBake` reconciles
product inputs and derives meshes; `SdfMeshDresser` retains poses, draws and picks;
`SdfMeshBakeGpuWork` carries each batch to the device and back. Each persisted
stage keys its output from the code reachable from its production entry points.
The sampler also keys its compiled kernels and uses the same lattice writer
for dispatch and cache lookup. Contouring requests additional samples for
creases and material cuts, so a contour change can reuse any request it makes
unchanged. Its finished surface becomes the simplifier's input. The store keeps
those surfaces and simplified meshes losslessly so downstream code receives the
same geometry on a hit as on a miss. The final entry still uses the drawing
codec's position and normal encoding.

`SdfMeshPathBake` reads the latest usable stage. A simplifier edit starts at a
stored contour when present. The next stage's identity incorporates its
predecessor, so a field-kernel edit invalidates all downstream products. Hot
reload folds applied changes into the closures and a group with work from a
superseded revision cannot publish a cache entry. See the
[bake handbook](../rendering/sdf/handbook/sampled-fields.md#the-mesh-bake-samples-what-it-hashed) for the
input, product and invalidation witnesses.

Appearance has its own boundary of the same kind. `SdfProgram`'s constructor, the
closure's program root, derives the field from the field's inputs and an
`SdfAppearanceOutline` alone (material count, glass materials, declared screens),
and `SdfProgram.Of` packs the `SdfAppearance` into the stream's tail after it
returns, so a material, paint or screen edit and an edit to their packing keep
every stored mesh. Material facts that shape a mesh enter the group's geometry
instead: each shape's material by place, and glass. Real shared dependencies stay
in the closure until their ownership is separated.

The owner explicitly includes compiled cartridge JSON twins in this decision.
Only their authored sources are committed; consumers compile those sources,
and semantic compile/decompile round trips compare results produced in the run.
The owner also includes the Maths coverage ratchet, its numeric floor and all
recorded Maths registers in the no-recorded-ledgers ruling. The structural checks
hold declaration/binding parity, member-reference resolution and waiver reasons;
they read no recorded file and write no register. The retired ratchet
grandfathered uncovered public members, so whole-public-surface completeness
requires that remaining API to be classified in authored declarations first.

## A repeated place is instanced, not stamped

A place a world stands many times (a room of game stations, each a table
with its chooser, consoles, every game's board and every token) is one
definition the document carries once and the world stands once an instance.
Stamping it once a place in source made the document grow with the room: twelve
stations of eighteen games compiled to 42 MB, 84M of compile work and a printed
source past the parser's limit, nearly all of it station copies differing only
in which station's rows they read.

**Placements.** A placement carrying `instances` (each a frame: a position, a
yaw and a parent) is an instanced row, and a row whose id spells the instance
token `$instance` and whose parent or attach placement names an instanced row
or another such member is one of its members (`WorldPlacementInstances`). The
document holds them once. `WorldPlacementInstances.TryStand` is the one door
from that form to the rows every reader meets: the authored document parse
(`WorldJsonPayload`, under a load, a compile's validation and a boot) runs it,
and it writes one row an instance, in which every `$instance` any string or map
key of a member spells (its id, its parent, a response's row or key, a board's
topology, an inhabit's keys, a deal's rows, a literal text) reads as the
instance's ordinal, the instanced row stands at the instance's frame, and
`instance` records the ordinal. It substitutes over the row's parsed tree, so
only strings change and two keys one ordinal makes equal are refused by name.
It counts every row it would write before writing one and refuses past
`WorldPlacementInstances.MaxStoodRows`, so a small source cannot ask the load
for unbounded rows. Past that door a station's rows are ordinary rows, so the
authority, delivery, disclosure, picks, colliders, the stamp pool and the deal
sweep (whose children keep their template's instance, at a re-deal too) see
exactly the rows a stamped source wrote. A document read from canonical bytes (a
checkpoint, a replay, a delivery, a projection) was written from rows already
stood and expands nothing, so a peer cannot make a receiver expand. A member the
door cannot place is left as written, and validation refuses it by name, as it
refuses an instanced row in a document read from bytes or added by a mutation.

**Prototypes.** A prototype is never copied per instance. A palette paint's
colour or ink cell, or a text paint's template, may spell `$instance` (a whole
key, `state.gameStationGame.$instance`, or a family member's index at the end of
a row name, `state.goStoneCodeOf$instance.17`), and reads the instance of the
placement wearing it. Only a still placement (the static program's rows,
`WorldPlacementStamp.IsStatic`, a deal template judged as the still children it
deals) may show such a prototype, and only one standing for an instance, through
any of the prototypes a row can show (`WorldPlacementInstances.ShownPrototypes`:
its own, a response's, a deal or scatter variant, a contribution's slot); a look
and an attachment stand for no instance and are refused. Validation binds each
such paint at every instance that shows it, in the placements partition, so the
prototypes partition reads no placement, and an edit to such a paint is never
the prototype's alone (`WorldPrototype.DiffersInShadingAlone`), so the
placements partition judges it again. Presentation resolves the token in one place, the static program's
palette (`WorldPlacementStamper.InstanceOf`, a palette per prototype and
instance, `WorldStaticPalettes`), with the presentation manifest registering
each instance's cells and surface text (`WorldSurfaceText`, a slot per text
paint and instance). Each instance's palette is registered as one block in the
prototype's slot order, as a tinted copy's is, which is the form a mesh
instance's palette offset (`SdfMeshInstance`) draws one geometry through; a
rigid static template, which has one palette, refuses an instance-reading
prototype.

**The invariant: an instance reads, draws and discloses only its own
instance's state.** For placements the expansion is the one door, and it
leaves nothing to resolve after it: a hidden hand's rack, a hidden rank's face
and every response it disclosed per reader before are concrete rows disclosed
exactly as a stamped row was (`WorldStateDisclosure`,
`WorldPlacementResponse.Disclosed`). For prototypes the door is
`WorldPlacementInstances.Resolve` at the wearing row's `instance`, reached only
through the static palette and the manifest, and every cell it names is read
through the reader's state mirror, which holds only what the reader's
disclosure gives it. Every cell a palette binds, a resolved instance's
included, is a read the manifest binds, and so a row of the scene's read set
([the residency decision](residency.md#a-world-is-resident-once-and-an-instance-is-an-overlay-on-it)),
so a stream that may not read one never shares a scene composed from it, and a
projection observes it. An authored `instance` that names another station's
ordinal reads that station's cells as any authored binding would, and still
only those the reader may read.

Options weighed. A key beside `$body` resolved per wearing placement alone
would have shrunk the prototypes but left every station's eleven thousand
placement rows in the document; expanding at compile time would have kept the
document's size; and a placement family every reader understood natively
would have touched every reader of a placement for no runtime gain, since a
room's rows cost the same once expanded.

## Verification must match the claim

Validate physical limits and report useful failures rather than silently
truncating authored content. A measured capacity, an advisory performance
estimate, and a regression threshold serve different purposes and must be
identified as such. Device failures and unsupported features should have
explicit recovery or refusal behavior.

Use tests for the contracts they actually exercise, and run World for behavior
that depends on its composition and command processing. The quarantined
experimental engine Post harness is not an active verification gate. Current
emulator batteries and other live suites have their own scope; see
[development](../development/README.md).

Keep current limitations in the owning guide. Dated test results belong with
their candidate and environment, rather than in a hand-maintained table that
implies permanent certification of every feature. Readers should still be able
to learn what the engine does without inspecting source code first.

## Internal contracts can be corrected

Puck's internal names and document shapes can be changed with their callers,
examples, and verification. Do not accumulate migration aliases solely to retain
an accidental internal design. Package and release promises, when made, need
their own explicit compatibility policy rather than being inferred from an
internal schema's version label.

A format's own magic and version are what refuse data it cannot read. The codec
that owns a wire, checkpoint, tape or cache writes them in its header or
handshake and refuses any other by name before any state changes, and a change
to its layout raises the version in the same change. No ledger records a
layout. A store identified by its content already rejects by content and
needs no header.
