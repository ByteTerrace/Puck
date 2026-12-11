# Portals in play

Player-placed, moving and cross-world doors authored as `.puck` rules over pooled bodies and latched door frames (never `upsertPlacement` in play). Static `portal.open` (`WorldPlacementPortal.Open`, `WorldPortalClosures`), `portal.gate` (`WorldPortalGate`), and followed-row door agreements (`worlds/standard/agreement.puck`) are built on static doors.

## The design

**A door that moves rides a body.** A door stays a placement, and the
placement rides a body through the attach facet (`WorldPlacementAttach`). A
body already carries a fixed-point pose, its previous pose, a velocity, an
orientation, a teleport flag and a place in every checkpoint, snapshot and
hash; the portal face is the one facet that does not follow it, and the
validator refuses it for that reason, which this design removes. A pool of
such doors costs one body and one reserved screen slot per door, open or not;
a world that wants doors of several sizes declares a pool for each. A door
whose `open` cell is zero is a wall, and a door whose counterpart is closed is
a wall. Rejected: a row per door through `upsertPlacement` (refused past the
boot reservation, revalidates the whole document per shot, cannot take an
aim), a placement pose bound to state cells (a body's state kept twice), and a
door as a new engine entity (a second implementation of pose, checkpoint,
interpolation, disclosure and transfer).

**1. Aimed placement.** The aim is the seat's pointer ray, already a recorded
command (`WorldPointerRayCapture`, `SourceRay`); a pad's reticle is the same
ray through the view's centre. A `casts` row names a ray source (a seat's ray,
or a body's facing with an offset), a reach, how many doors the ray may pass
and optionally a rectangle to fit; a rule reads its answer as facts (hit,
point, normal, distance, owning placement, doors passed, fit). A cast is
answered once per tick per owner that reads it, compiles onto the directed
surface query the tether aims with
(`IContactField.TryNearestSurfaceAlongDirection`), and is charged as rule work
by its worst case. The fit builds the door's rectangle on the hit (its top
along the body's up, or along the ray on a floor or ceiling), casts back from
its centre, corners and edge midpoints, and fits when all land on one plane
within an authored flatness, the space in front is clear to an authored depth,
and it overlaps no open door; a missing corner slides the rectangle by a
bounded sequence of steps. Whether a surface admits a door is the author's: a
rule's gate reads the surface's author-named traits, `spatial` influence
volumes (a "no doors" volume) and anything else a rule can read. `pose` gains a
cast's frame as a source, with an offset along the normal; posing a door is a
teleport.

**2. Queries through doors.** One function walks a segment through doors: it
finds the nearest open door the segment enters from the front, cuts the
segment, maps the remainder through the pair and repeats until the segment
ends or the bound is reached. Line of sight, ray hits (reported in the leg's
space with the map that leads there), directed surface queries, tether aims
and hold reaches are written as that walk; a tether crossing a door keeps its
length along the bent path, its anchor held as its image. The walk is a layer
over the world's provider, composed where the opening and seam layers are
(`WorldPopulation`'s contact field composition), and the sight provider is
folded into that composition. A segment passes at most `doors` doors (an
authored number per query, a world default and an engine ceiling); past the
bound, at a closed door, a gate that refuses the query's channel or a leg the
far world will not serve, the glass is an obstruction. A body halfway through
a door has an image on the far side, the same body seen through the pair's
map and clipped at the exit's glass, computed on demand and stored nowhere;
the body broadphase lists it, and the part past the glass meets far-side
ground through the map, as a seam's neighbour does
(`WorldAdjacencyContactField`). Routes gain an edge through each open pair. A
world with no open door pays one test against an empty table.

**3. Moving doors.** Door frames are latched once a tick, after the bodies step
and before the crossing scan, keeping each door's previous frame; every
consumer (the crossing scan, the opening layer, the query walk, the crossing's
map and the client's snapshot) reads that one table. The crossing is swept in
the door's frame: the body's previous position in the door's previous frame
against its current position in the door's current frame, through the
existing `WorldFaceRegion.Sweep`, so no speed of body or door tunnels; the
crossing point on the straight line errs by at most r·θ²/8 for a door turning
θ a tick about an axis r away (about a millimetre for a full turn a second a
metre off, at sixty ticks). Velocity is carried relative to the door: the
body's velocity relative to the entry door maps through the pair and the exit
door's velocity is added, so a door dropped onto a still crate throws it out
at the door's speed and a body riding a platform through a door on the same
platform never crosses. A door's velocity is the difference of its two latched
frames. A pair may face any two ways: position and velocity map through the
pair's rotation, the velocity is split again against the arrival's up, the
heading is laid onto the plane across that up, and the body's attitude and the
seat's camera ease upright (the camera's ease authored in the standard's
camera program); a seam keeps the up-preserving restriction. A carried body
crosses with its carrier; a door that closes on a body leaves it on the side
its origin is on.

**4. A door onto another world, opened in play.** Each world owns the door that
stands in it: the source opens its own pooled door and the destination one of
its own, a socket its author declared for visitors. Neither world writes the
other's document or state. The pairing is a lease:

1. A rule in the source opens a door naming a destination and an opener; the
   authority resolves the destination once, with the opener's identity, and
   keeps the session on the door.
2. The source sends an offer: the source authority and the opener's verified
   claims, the door's size, and optionally where it would like the socket (a
   socket's name, or a ray in the destination's coordinates when aimed through
   a view of it).
3. The offer arrives as a fact the destination's rules read at a tick
   boundary; a rule accepts by posing and binding a socket, or lets it lapse.
   The offering principal needs a grant over the socket.
4. An accepted offer is a lease both sides hold, with an epoch and a deadline
   in the source's ticks, as a transfer reservation is; either side may close
   at any time.

Everyone who passes goes to the session its opener resolved; the
destination's admission judges each traveller, and each crossing is reserve
then commit. While the lease holds, the near world serves the far side from
the picture the far world delivers to the door's own session, so a ray learns
nothing the window does not show, and a straddling body meets far-side ground
under the seam's bounded admission (`WorldPopulation.AdmitAdjacencyResponse`).
A ray's answer crosses; a change to a foreign body does not, except as a
transferred projectile or an addressed effect the far world's grants admit,
which waits for the unbuilt interaction settlement
([the world model](../architecture/worlds.md#the-idea-in-plain-terms)). A
hostile destination can lie only about its own side, and what it sends is
taped, bounded input. A destination row may leave its world reference to be
supplied at opening, from an address in the opener's identity facts; that adds
a way to name a world after boot, so it is the last step.

**5. Determinism.** A door is authority state that follows no observer. Its pose
and motion are its body's; open, owner, pair and expiry are state cells; the
resolved session and the lease are host state checkpointed beside the crossing
latch and transfer leases; the aim is recorded input; the cast runs in fixed
point against the contact provider. Door frames change at one point in a tick,
and a body crossing several doors resolves to one winner
(`WorldFaceCrossingClaim`). A replay re-applies each in-place crossing with the
two frames it was recorded with (`WorldInPlaceCrossing`). Foreign input enters
at the tick boundary and is taped. Two limits: a leg served from another
authority's picture is only as repeatable as that picture, whose neighbour
records are not yet addressed by tick; and a client's predicted door is
presentation and decides nothing.

**6. Rendering and memory.** Each visible glass is a nested view, rated and
sized by the nested-view table (`WorldRenderSettings.NestedRefresh`,
`NestedViewQuality`, `render.nested`) and bounded by `views.nestingDepth`. Many
doors onto one world are many views of one residency, shared under
`WorldSceneProof`, so the memory bound counts destinations and disclosure
classes, never doors. A closed door must cost only its registration (to be
measured); the rate floor is the author's lever for more visible glass than a
frame affords; two facing doors can sample their own previous frame for levels
past the first, an approximation the author chooses in the nested table; a
moving glass tests the footprint quantization; and interest follows doors, as
the seams decision names a window anchor for disclosure.

**7. The authoring surface.** The engine adds neutral mechanisms; every concrete
choice is data:

| Engine mechanism | Where an author writes it |
|---|---|
| A door may ride a body | `attach` on the door's placement |
| Open or closed | `portal.open`, bound to a cell |
| Who may pass | `portal.gate`, a predicate over the traveller |
| A cast and its fit | a `casts` row; `cast(...)` facts in a rule |
| Pose at a cast | `pose` with a cast as its source |
| Surface traits | a list on a solid row, with a world default |
| A door onto another world | a `linkPortal` effect naming a destination and an opener; an offer fact and an accept effect in the destination |
| How many doors a query passes | `doors` on the query, with a world default |

The standard package (`worlds/standard/doors.puck`) offers a door pool template
(door bodies under a kit with no collider, attached door placements with portal
and window, and a keyed state row of owner, open flag and expiry), a pair
template and a socket template, an aim cast with a fit and a reticle, the
placing ability as rules (an input pattern per end, a gate over the cast, the
trait and the owner's count, effects that pose, set cells, start a timer and
emit a cue, and a closing set), and its defaults: a pair per player, placed
only on surfaces carrying the trait, no placing through a door, and a
cross-world door that admits its opener's party.

**8. The debug-world probe.** A gallery room in the painting wing, where a visitor
picks up the door ability at the threshold and meets five stations: a gap too
wide to jump between two pale walls (pale walls take a door, dark ones do not,
and nothing says so); a lamp lit only when a beam, a cast, reaches a sensor
round a corner through the visitor's doors; a high ledge reached by falling
into a floor door and leaving a wall door; a panel sliding on a track whose
door moves and throws a crate at the panel's speed; and two facing doors. The
plaque says what a visitor should have found. The combat yard gains sentries
that sight and fire through doors and projectiles redirected by a pair; a door
from the valley floor to a socket on a moon is the cross-world case with a
change of gravity, its content waiting for the owner's word.

**At MMO scale**, an MMO's travel is mostly doors a player opens (a mage's
portal, a summoning stone, a dungeon's party entrance, a house door), each a
destination, a display and a transfer. The attacks the pooled, leased door
closes: flooding (a pose and a cell bounded by a pool; offers metered per
identity), abduction (the door's gate and the far world's admission, title
staying home), spying (a door shows what the far world would send that
observer), fighting across a boundary (no effect reaches a foreign body except
by its authority's grant), a lying far side (bounded taped input), duplication
at a closing door (a body is on its origin's side; across worlds the transfer
lease), and a stale lease (deadlines in the source's ticks, either side
closes).

| Invariant | Enforced by | Where the guarantee stops |
|---|---|---|
| Every consumer of a door reads the same frame for a tick | The latched door table is the only producer of an opening for a door that can move | Presentation between two latched frames; another authority's picture of its door |
| No gameplay ray stops at open glass, and none passes more doors than its bound | The population's one composition of the contact and sight provider | Navigation's route edges; camera clearance and effector probes |
| A body is in one place | One winner per body per tick; images stored nowhere | Across authorities, the transfer lease |
| Play writes no document | A convention, not a guarantee: the standard ability's effects are a pose and cell writes | An author's own `upsertPlacement` rule |
| A far world changes nothing here | Far-side answers enter as taped input through the seam's bounded admission | The bound itself |

## The settled choices

Each follows from the owner's rulings (a crossing is continuous motion; doors
far less restricted than Portal's; authority placed per world):

- A body crossing a moving door keeps its velocity relative to the door.
- A door pair may face any two ways, and a body is righted after it crosses.
- A door onto another world is two doors under a lease, each owned by its own
  world, never one world's write into another.
- A door may open onto a world the source's author never listed, named by an
  address the opener's identity carries; it stays the last build step.
- The moon door is built as debug-world content on this mechanism.
- The standard package's cross-world door admits only its opener's party by
  default, an author's value any world overrides.

Open, each with its owner: what a closed door holds and what sixteen open ones
cost, and whether the previous-frame corridor is worth building (step 10);
whether traits replace the grip facet or sit beside it (step 7); which grant
verb admits an offer over a socket (step 12).

## Build order

Every step is open. A [multi-seat](multi-seat-client.md) seat in another world
and [the moon on another authority](open-items.md#the-debug-world-at-mmo-scale)
both cross doors, and so wait on this work.

1. **Live door frames.** Latch each moving door's current and previous frame once per tick; resolve `attach` door frames from the carrier body's full orientation; route crossing scan, opening layer and in-place map through the latched table; lift the validator refusal for attached doors; make state-bound door positions live teleports. Today a door on a row whose position reads a state cell fires where the row first stood, because `WorldFaceCatalog` caches its frame; the step's lane first writes that failing scenario. *Check:* rule-posed and state-bound doors cross cleanly on the next tick and close into walls.
2. **Relative sweep.** Sweep bodies in the door's moving frame and carry velocity relative to the door; carrier + door on one body never cross. *Check:* moving door sweeping over a still body at three speeds crosses once and imparts door velocity.
3. **Scan broadphase.** Query body broadphase for bodies near each open door instead of scanning every body against every door; verify pair counts drop with a closed pool and two open doors.
4. **Any two faces.** Lift the up-preserving restriction on crossings, split velocity against arrival up, and smoothly right body attitude and camera view (floor-to-wall drop turns fall speed horizontal).
5. **Door layer for queries.** Compose a bounded multi-door segment walk (`doors` hop limit) for contact, `$los` sight and tether queries, carrying tether anchors across crossings.
6. **Casts, fit & `pose` at cast.** Add `casts` rows and `cast(...)` rule facts (surface hit, fit, edge slide, overlap rejection) and `pose` at cast so doors land flush.
7. **Surface traits.** Add solid surface trait lists + world default (decide whether traits replace or sit beside `grip`).
8. **Standard doors & gallery room.** Author `worlds/standard/doors.puck` (door pool, pair, socket, aim cast, placing rules) and the 5-station gallery room (gap, corner beam, floor-to-wall jump, moving panel, facing mirrors).
9. **Straddling images & far-side contact.** Compute on-demand straddling body images for projectiles and far-side ledge support while standing in an open glass.
10. **Many-doors cost reading.** Windowed RTX 4070 run over 0, 16 closed, and 2/8/16 open doors plus a moving panel (`world.budget`, `world.residency`, `world.rates`) to decide closed-door release policy and previous-frame corridor work.
11. **Opener-bound moving door & `gate`:** extend static opener/gate support to moving pooled doors and party admission.
12. **Sockets & door leases in one process:** extend static followed-row sockets to pooled doors posed by destination rules; pick the grant verb admitting offers.
13. **Two-process & Azure leases:** verify followed-row door leases with source killed mid-lease and destination killed mid-lease.
14. **Navigation edges through open doors:** expose open door pairs as `world.navigation route` edges and remove them when closed.
15. **Combat yard station & moon door:** sentries sighting/redirecting projectiles through pairs; valley-to-moon cross-gravity door, whose content the owner has held for now ([for the owner](owner.md#deferred)).
16. **Dynamic destination at opening:** allow opening a door onto a world address carried in the opener's identity facts, refusing unauthorized addresses by name.
17. **Feet inside session scenes.** The owner ruled that bodies in screens and portals stand on their ground like local ones ([decision](../decisions/rendering.md#in-world-devices-and-screens)): give a session scene's stamp source (`WorldSessionStampSource.Field`, fed by `WorldSessionSceneEmitter.QueryField`) the destination's query field for every scene a body is drawn in, at the cost of surface probes per scene. *Check:* a body standing on a slope in a session screen and in a portal plants both feet as it does in its own world, and `world.budget` names the probes' cost per scene.
18. **A portal placed on a moon.** A player puts one portal on the ground and its pair on the moon, run with rather than a set piece (the owner queued it, to be built after the static and moving portals above, and it depends on the moon door of step 15, which the owner has held). It needs: a portal pair opened at runtime by a player's action, authored as a rule; an aim at a surface rendered at astronomical distance, since the moon in the sky is the moon one visits ([valley and moons](valley-and-moons.md)); a crossing between different gravities; and the moon's own grant to admit a visitor's portal, where the moon offers sockets and grants a visitor's offer (the sockets and offers of the design above). *Check:* from the valley, a player places one portal on the ground and aims the other at the moon's surface, crosses, and arrives under the moon's gravity; a moon that grants no visitor's offer refuses the second portal by name.

## Static portals, panels and the way home

These concern the gallery's authored portals and their panels
([decision](../decisions/play.md#portals-and-their-panels)), beside the build
order above.

- [medium] Next architecture pass: route level 3's portals to the labs through
  their panels (`galleryPortalLibrary` in `worlds/gallery/portal-library.puck`,
  one `portalEntry` a lab), give the labs their way back, restore the portal
  lab's library of labs (`labs/portals.puck`), and bring back the endless fall
  and the linked portal pair
  ([what was taken out](../../worlds/gallery/README.md#what-was-taken-out)).
  The gallery stays isolated meanwhile, its twelve portals mirrors.
- [medium] The rest of the way home: a `portal.return [all]` verb over the
  same record, a way back to an origin on another machine (the record names
  the authority, not a reference that reaches it), and the labs' way-back
  frames as origin routes once the gallery routes its portals to the labs.
  Check: a crossing from the world-link lab to the moon and back lands before
  the lab's door; one from the debug world's lawn lands on the lawn.
- [medium] A federated portal group as a library entry: a hub's membership
  row members join and follow, expanding in a library's list. Missing: routes
  whose entries come from a row (`WorldFaceRoutes.Entries`) and destinations
  minted at runtime for a member's remote world. Check: a joining world
  appears in every member portal's panel at the tick its follow adopts the
  row, and a portal pointed at a leaving member shows the mirror.
- [medium] A mirror's crossing turns the traveller about the face's centre
  line (`WorldFrameIsometry.MapVector`) while the glass shows a reflection: a
  reflected crossing needs a mirrored arrival in `WorldBody.CrossInPlace` and
  its replay tap.
- [medium] A routed door draws no straddle clip (`WorldPortalStraddle` skips a
  face with routes): derive the clip per recorded route when one is authored.
- [low] A per-viewer route (a player's worn screen pointing a portal for that
  player alone): a viewer-keyed cell read by the presentation for its own
  viewer's session, which needs a per-viewport session.

---

[Plans](README.md) · [Cross-world](cross-world.md) · [Open items](open-items.md#next)
