# Play: decisions

The choices behind [the play programme](../plans/play.md), each with the
problem it answers and what follows from it. The world model is owned by
[Worlds and federation](../architecture/worlds.md); the finder's landed
foundation by [the server README](../../src/Puck.World.Server/README.md#principals-and-grants-worldgrantscs);
the MCP contracts by [`Puck.Mcp`](../../src/Puck.Mcp/README.md).

## The game

**Local games reveal the MMO (the owner's ruling).** A player starts in local
games that run on their own machine; completing them reveals that the MMO
exists, and the same worlds then run against a hosted server. So every world
must run well both locally and from the server, and testing the hosted
deployment and connecting to it is part of the ordinary work, not a later
phase.

**One world, many perspectives (the owner's ruling).** Different players see
and play the same world through different perspectives and game systems that
all interact: one plays a city as a builder from above, one drives a car
through it, one moves in its crowd by possessing a citizen. Shifting between
perspectives is a long-term player unlock. So a world's people and vehicles
are real engine bodies that a seat can possess (its autonomous producer
standing down and resuming on release), a seat's perspective (layout, camera
and verbs) is authored per seat, progression gates which perspectives a seat
may enter, and many players may inhabit a world's bodies against a remote
authority. The owner's words: "someone might views the city as if playing
Civilization or Sim City. Others might be a driver in a car, others might be
the people moving around in it (imagine possessing a random NPC)." The
[city plan](../plans/city.md) builds the first instance.

**The debug world is the proving ground.** The reference game was once one
document, the island with its districts, and before that a quilt of ground
corner authorities. Those worlds (the quilt, the island and the One World) are
quarantined under `experimental/` and are pending no re-admission: the debug
world is the benchmark that shows the features compose and run well on the
target machines, and the inspiration authors draw on to build their own worlds.
Each feature the quarantined worlds hold that the debug world lacks is ported
into it, one place at a time, rather than revived in place.

**Its places do real work (the owner's rulings).** Every plan proves itself in
the debug world. Each place is the forcing function for its whole domain, not
one feature: the meadow pushes everything foliage and ground cover (grasses,
flowers, shrubs and trees). The places compose into one cohesive world under
the selected art direction ([valley and gallery](../game/art/valley-and-gallery.md)),
so features meet at their seams instead of standing apart. Most of its features
are debug tools disguised as architecture: the avatar studio is a lawn pavilion
that visitors use as a photo area. Polish is engine systems doing real work,
not toy demonstrations. A feature that fakes the system it shows proves
nothing. The owner kept the lift as it is: its displays and its ride stay as
authored.

**The release launches from a hub.** The debug world models the planned
release (the owner's ruling). A hub world is the launching point for player
worlds; character creation and selection fit into it, and players may drive
hubs of their own. A design for menus, saves or world switching reasons from
that whole shape, abstractly, never from the one world at hand.

**One menu opens on the Menu button and Escape (the owner's ruling).** Asked
which pad buttons should open which menus, the owner answered: "I feel like
this is being overcomplicated. All I really want is a basic ass pause menu that
would exist in any game! In an MMO, pause menu doesn't pause the server (same
with a competitive FPS or really any multiplayer game). Single player pause
menus are 'true' pauses.", and later ruled that the journal is the menu. There
is one menu, the player's menu (the standard's `menu.puck`), made of pages
(companions, quests, marks, notes) that a screen worn on the body shows.
- The pad's Menu button opens the menu for the seat that pressed it (the
  keyboard's Escape and I and the View page's West no longer do: the standard's
  controls are [a minimal base](input-channels.md#the-standards-controls-are-a-minimal-base)).
  It is an ordinary row of the standard's `menuPlay` overlay, which an author
  overrides by id like any other binding, and `body.press menu` opens it from the
  console. No source is reserved to the host and no second menu exists beneath
  this one.
- Whether opening the menu pauses the world is the world's pause policy (the
  owner's ruling, below). Pause or not, the seat's held input releases as its
  mode switches.
- It offers exit to the hub and exit to the desktop, plus swapping worlds
  wherever the release or an author supports it.
- The menu is authored in the standard package and styled by the skin. The
  engine supplies the UI tree, a player-safe save and the leave and quit
  operations.

**No world can keep a player from leaving.** The menu carries that guarantee
itself, so no second menu exists to carry it. The menu's Exit to hub and Exit to
desktop are the engine's entries: the one door that opens a seat's menu composes
them after whatever the world authors, no document can remove or replace them,
and a world that authors no menu still gets one holding them. The guarantee
stops at a platform overlay that takes the button before Puck sees it, at a
passthrough source holding the keyboard (its Escape is the source's until the
reserved Control+Alt+Escape of `SourceFocus` returns the keyboard), at a world
that rebinds every source that opens the menu, and at readability: a world's
skin styles these entries with the rest of its menu.
[The hub plan](../plans/hub-and-saves.md#build-order) builds the entries (step H5);
nothing enforces them yet.

**Pause is a world policy (the owner's ruling).** The owner: "when in
local/co-op mode pause is the default behavior. Worlds can define a shared pause
if authors like (think like StarCraft allows), but our MMO follows standard no
pause because it's persistent. The MMO world might even federate to such worlds,
imagine an instance where we allow pauses to make runs less stressful."
- **Local and co-op play pause by default.** Opening the menu pauses a world
  whose players are all local to the machine, couch co-op included.
- **Pause is a policy an author sets on the world:** `none` (a persistent world
  such as the MMO), `local` (the default for local play) or `shared` (any player
  may pause for everyone, as StarCraft allows, with whatever limits the author
  authors).
- **A persistent world never pauses.** A world it federates to, an instance for
  example, may allow pausing under its own policy, so a run can be less
  stressful.
- A session another person shares over a network is a shared session: `local`
  never pauses it, and only a `shared` policy lets a player pause it.
  [The hub plan](../plans/hub-and-saves.md#the-pause-policy-h6) designs
  it.

**Menu and an emulated console's Start** (the owner's ruling). An engaged
machine reads the pad's Menu button as its own Start, so Start would have had to
move off the button that opens the menu. The owner chose: "Hold Menu for pause:
while a cartridge is engaged, a tap of Menu is the emulated console's Start and
holding it (about a second) opens the pause menu; elsewhere a tap opens the pause
menu." The menu is the one menu above.
- Outside an engaged machine a tap of Menu opens the menu. I, Escape and the View
  page's West open it from every state their input mode offers them.
- While a seat is engaged at a machine, a tap of Menu is the machine's Start and
  a hold of about a second opens the menu (the standard's `menuPlay` takes the
  hold as `hold`; a second hold closes it). The standard's menu overlay binds the
  button to both channels (`startSources`), and the seat's input mode decides
  which one answers: an engaged machine's family offers `start`, and the menu
  family stays offered there so its pages take the seat's controls.
- The machine still receives the Start press of a hold. Sending it Start only on a
  tap's release, and nothing on a hold, is the engine's input step recorded in
  [the hub plan](../plans/hub-and-saves.md#withholding-a-holds-start-h4b) (H4b).

The owner's further rulings on the shape:
- **A character claims, a world clamps.** A player's identity carries its own
  look and kit into every world. Each world may restrict or restyle what it
  admits, as it already clamps the identity's motion rates.
- **Exit to menu goes to the hub world.** The hub world itself is the menu's
  destination, and character selection, the world list and player hubs are
  places in it. There is no separate shell outside every world.

The owner's rulings on the hub design's open calls:
- **The first character is a default, then the studio.** A new player gets a
  default character at once and starts at the hub's character place, where
  they can change it.

A player save is the owned identity document
([worlds you own](../architecture/worlds.md#terms)).
The design refines it rather than inventing another.

**A surface is one description.** An island built from separate
descriptions (hand-placed creation piles, painted lattice heights, flat prop
scatter, detached ground quads) agrees with itself only by eye, so the surface
a player sees and the surface they collide with drift apart, and the owner
ruled such a world unplayable. A solid is therefore rendered and collided from
one declaration, and presentation-only decoration is a non-solid placement: a
solid placement carrying a wallpaper fold refuses by name.

**The standard is a package.** `worlds/standard/standard.puck` composes the
authored skin, controls, camera and companion documents; an importing world
refines their rows by id, overrides them, or replaces them. A world that
authors no `theme` draws the engine's neutral one, and the live worlds import
the standard skin from `worlds/standard/skin.puck`. Each shared value has one
home in that package, referenced rather than restated.

**Recovery is authored per world.** A body that leaves the playable space is
stood back up by a rule the world authors: the standard's `fallRecovery`
(`worlds/standard/recovery.puck`) stands a body that falls under the recovery
floor at a spawn, and a world that wants the sector it left lays the depths with
`fallDepths` and writes its own rule, as the old debug valley did (prior art in
`experimental/debug-world/valley.puck`). The engine supplies the pose operation, never a
catch-all floor.

**No world runs inside another.** How worlds link and modules nest is
[the language's decision](state-and-language.md#the-language). A world on a screen inside another is a
linked world rendered through a screen source, and a live capture of the
containing window is the weaker self-reference case, bounded by a structural
rule. A desktop representation, an explicit field proxy, and a
cartridge-compatible rendition are distinct products; shaders and meshes do
not translate to handheld hardware by themselves.

**Places are modules** imported under an alias and exporting only their control
rows. `granaries.puck` moves under the modules rather than disappearing; the
quarantined documents, scenarios and canaries are deleted once the successor
signal for each exists.

**In-flight state at transfer:** drop and re-derive what the engine can
recompute; carry what the player can perceive.

**Orleans is the first hosting substrate, under "Stay Puck":** no Orleans type
outside the adapter, a grain is a world instance, the silo hosts the door,
hosted persistence goes non-private through the silo's own managed identity,
clustering rides Storage. The hub is owned by the platform's public-content
identity, the principal whose container the front door already serves
anonymously, never a person's container; Orleans hosting is its prerequisite,
the identity is not.

**Wave 4's music is synthesized end to end.** Authored music is tracker-style
data under a structural layer, no sample assets ship, the decisions (tick
clock, director, judge, instrument machines) live in the simulation and sound
stays presentation. Prior art: iMUSE, Breath of the Wild's state-cued sparse
layers and event stings, Hi-Fi Rush's generous judged windows.

**Namespace normalization runs once, last, tree-wide.**

**The verification rules the game earned** govern all repository work: every
durable artifact declares its own falsifier, security claims default the other way, and verify by running and by content.

## In-world consoles

**Secrets and in-world consoles are diegetic (the owner's rulings).** A console
a player finds in the world, such as the hidden command line at a gallery
display, draws on the object's own screen in that screen's look, never as a
HUD panel or overlay in a seat's view, and nothing on screen hints that it is
there. The owner's words: the console "was supposed to be diegetic, part of the
station screen with the same look/feel. We really want to sell to players that
they are finding secrets that are literally baked into the game world."

**Observation is a designed way to learn (the owner's ruling).** The owner's
words: "'screen looking' at other players will be highly encouraged as a way
for others to learn simply by observing." So an in-world screen shows its state
to every onlooker. What a console shows (its open mode, the line as it is
typed, its replies) is authority state of the object, keyed by the object
rather than by the player using it, and every observer's view of that screen
draws it; its type is sized to read from a step or two behind the one typing.
The standard's terminal console (`worlds/standard/contexts/terminal-console.puck`)
and the gallery displays' terminal mode (`worlds/gallery/shapes.puck`'s
`terminalScreenPaints`) are the worked example.

**Most UI is diegetic (the owner's ruling).** Player-facing interfaces, such as
a quest record or an inventory, live on objects in the world that the player
engages, as the game stations' screens do. They are not flat overlays in a
seat's view. An overlay is the exception that a world chooses, never the
engine's default.

**Lock-on targeting is a must-have (the owner's ruling).** A player can focus a
target, as Z-targeting does in Ocarina of Time and lock-on in Metroid Prime.
The camera frames the locked target, movement strafes around it, the player can
cycle targets, and the target's information is shown diegetically. The
mechanism is the engine's: camera ops, input patterns and a target query. What
can be targeted, how the camera frames it and what is shown are authored in
the standard package. The companion is the diegetic sign that a lock, or an
interaction, is available (the owner's ruling): before the press it flies to
the candidate the target query picks and marks it, so the press takes exactly
what the companion shows, and cycling moves it to the next.

**The companion is a diegetic marker (the owner's ruling).** Among its other
roles, the companion marks what matters, as Navi did. It flies to and
highlights points of interest, quest objectives and the locked target, so
guidance comes from a character in the world rather than from HUD arrows.

**The companion sees with its own eye, and introduces new places (the owner's
ruling).** A camera that shows the companion's perspective is the companion's
own eye, first person, and nothing is drawn for it: no camera carried, no
camera seen. The companion can introduce a player to a new area: it flies a
tour of the place's points of interest, a smooth and confident flight whose gaze
eases onto each subject and holds it while the flight carries on, and the
player sees that tour through the companion's eye before the view returns to
them, as the classic guiding-fairy introductions do. The tour is a real flight
of the companion's body, never a camera on rails.

**Players mark the world (the owner's ruling).** A player can mark targets
and points of interest, temporarily (a ping, the current lock, a short-lived
mark) and long term (marks that persist across sessions and show in the world,
on the menu's marks page and in the companion's guidance).

**The player's record is central and belongs to the player (the owner's
ruling).** The menu's quests and notes pages are an integral part of the
experience, in the direction Majora's
Mask's Bomber's Notebook points: a record of people, places and times and the
threads between them, with hints that update as the player learns. The scope
is much larger. The player has broad control over organizing it and over their
own notes: free notes, tags, links between entries, people, places and marks,
and their own arrangement.

**Quests are shared and chained (the owner's ruling).** A player can share a
quest with others. A recipient who hasn't met a chain's prerequisites starts at
the farthest part of the chain they are eligible for. The sharer sees who
accepted, who completed and who didn't meet the requirements, so a group stays
on the same page.

**Marks are shared with the group (the owner's ruling).** A player's marks are
visible to their group by default, and an author may allow fully public marks.

**The menu is one thing: pages on a worn screen (the owner's ruling).** The
owner's words were "Journal IS the menu": menu, journal and wrist panel are one
thing, a screen worn on the avatar's forearm and revealed through a cover in its
armour when the player opens it. The owner's terms (journal, wrist panel,
menagerie, pause read, action read) describe the player's experience and are
illustrative. Code, documents and tests name each piece for what it is and does:

| The player's word | What the code calls it |
|---|---|
| the journal, the menu | the menu (`menu.puck`, `menuPlay`, the `menu` channel, family and body register, the `menu…` rows), made of pages named for their content: companions, quests, marks, notes |
| the wrist panel and its flap | the worn screen (`worn-screen.puck`, `wornScreen`) and its cover; its mount is `{ part, at, shoulder, elbow }` |
| which forearm | the `wornScreenSide` register (0 left, 1 right); `menu.hand.left` and `menu.hand.right` ask for a side |
| the menagerie | the companion roster (`companion-roster.puck`, `companionRoster`, the `rosterKeeps<kind>` registers, the identity's `companionRoster` pool) |
| the pause read | the `focused` read: standing still, the arm all the way up |
| the action read | the `glance` read: moving, the arm part way up |

The avatar wears it on its left forearm by default, and a player can move it to
the right (the power suit's mount is the standard's `suitWristMount`, and the humanoid's unsuited form keeps its own,
`unsuitedWristMount`). Its look
is minimalist and suits the mecha-cartoon style, yet distinctive and full of
character, as the Pip-Boy is without its clutter. Opening it raises the arm and
the camera focuses in slightly, tastefully and smoothly animated, in the two
reads. Whether the world pauses while it is open is the world's pause policy.

**Companions live on the menu's companions page (the owner's ruling).** The
player keeps companions in a roster, a page of the menu, and swaps the active
one at will. The first two are Mintstitch and Tangerine
(`docs/game/art/companion-concept-pack/`), which are content names and stay;
their creations are the standard's (`worlds/standard/companions/`).
One companion is active at a time; the roster is owned by the character and
travels with them across worlds.

## Portals and their panels

**A painting portal is one module (the owner's rulings).** A portal is a module
an artist places, as the game stations and gaming devices are: one portal is a
row, and twelve, or any number, is a world placing it from its layout. Every
portal of the debug world set (the painting wing's canvases, level 3's twelve) is the standard's portal module
(`worlds/standard/portal.puck`), which shares everything it can: the canvas,
the frame's rings, the plaque, the rippling window face and the library's
references.

**A portal points at a library through a panel (the owner's rulings).** A
routed portal stands a control panel at its right, in the shape displays'
design language (the ochre elbow, cream and teal buttons, the chosen row lit),
and the panel points it at any entry of a library of destinations, as a shape
station browses its catalog. The library is authored data (a world's own list
of worlds, places and the faces a traveller steps out of), any portal can show
any entry, and a world authors its own library. The panel lists the library and,
last, MIRROR. The panel is the standard's control panel
(`worlds/standard/panel.puck`), and it is the panel a lift's car calls use too:
its choice is a cell its importer reads, whether that importer routes a door or
calls a car.

**A repoint is seen by everyone (the owner's ruling).** The panel's choice is
world state the authority writes, and the door reads it, so every player sees
the gallery's setting. A later upgrade lets a player's worn screen point a
portal for that player alone while everyone else sees the gallery's setting;
the door leaves room for it (a second, viewer-keyed cell a presentation reads
for its own viewer, beside the world's), and nothing assumes it is absent.

**One decision routes a door and its window.** A face's routes
(`WorldFaceRoutes`) name the destinations a door may lead to and the cell that
chooses among them. The authority's door scan reads the cell once a tick,
between ticks, and records the route beside the door's closure; the crossing it
mints, the session the window observes and the counterpart a presentation maps
the window through all follow that record (`WorldFaceRouting`), so the glass
never shows one world while the door leads to another, and no presentation
reads the cell itself.

**A portal wired to nothing is a mirror (the owner's rulings).** The owner's
words: portals "lead back to self when not connected to anything, just like a
mirror basically", and the renderer handles it efficiently. A routed door whose
cell names no entry takes its fallback route, which is the door itself by
default (`WorldFaceRoutes.SelfDestination`); a world may author another route or
`closes` instead. The glass shows the door's own world reflected through it, and
walking in steps the traveller back out of the same door, turned about, into the
room they left (an in-place crossing through the face and itself). A destination
the authority cannot resolve, cannot start or that refuses the door falls back
to the mirror too, for the window and the crossing alike, so a door is never a
wall, a dead end or a fall. The mirror is cheap by construction: its session
onto its own world shares that world's one image (`WorldImageClasses`: no second
stream), the presentation draws it as one more view of the world's own residency
(no second residency or composition), at the share of the screen its glass
covers and not at all while it is unseen (`WorldPortalVisibility`), and its
reflection is the ordinary window fit from the eye mirrored across the glass,
sampled with its window reversed, so no handedness reaches the renderer.

**A world wires only what it names (the owner's rulings).** The owner's words:
"We haven't connected the modular gallery to worlds yet, at least not
intentionally. Please ensure the module is updated so that artists can wire up
properly." Wiring is explicit and in two places a world owns: its library (one
list of `portalEntry` rows, whose references and destinations the module
derives) and each portal's starting entry, or none for a mirror. A world starts
no destination its library does not name. The gallery wires nothing, so its
portals are mirrors and the gallery booted alone starts only itself; a world
wires its showcase worlds as a consumer of the module (the old debug world did,
in `experimental/debug-world/destinations.puck`, prior art; the fresh debug world
passes empty `portalLibrary` and `portalWiring` to `galleryStand`), not as
something the gallery bakes in.

**A library is one list (the owner's ruling).** The owner asked: "Why two lists?
Are they effectively a single list?" An entry is either one destination or a
federated portal group, which expands to the group's current members in the
place the world authored it, so a world mixes "the garden", "my hub's
federation group" and "the lab" in one list, in its own order. The panel shows
the flattened list. A member that joins appears in every member portal's list;
a member that leaves disappears from it, and a portal pointed at it falls back
to the mirror. Designed below and not yet built.

**The way home travels with the traveller (the owner's rulings).** The owner:
"Return portals might not exist in a target world, or they might point somewhere
else." On crossing, the traveller carries an origin record (the world, the door
and the arrival they left from), so a destination needs no portal that names its
caller. A portal there that points at the origin returns normally; one that
points elsewhere leads where it points (A to B to C is legitimate chaining); and
the traveller can always go home through an authored return affordance (a menu
or companion "return to where I came from", or a standard return point the
module provides), which lands them back out of the origin door. The record is a
bounded stack: return goes one hop back, and "all the way home" goes to the
bottom. A missing or refused origin (that world is offline or gone) falls back
to the traveller's home world's arrival, and never strands them.

**Built: the carried origin and the origin door.** The way back is
`WorldTravelOrigins` on the traveller's mobility identity
(`WorldMobilityIdentity.Origins`): the doors it came through, each the
authenticated authority it left and the face it crossed there, so it rides the
reservation, custody and checkpoints with the identity and is recorded state
(rule 4). Only a destination's landing changes it (`WorldTravelOrigins.Arrive`,
from the transfer escrow's one landing): a crossing through a door adds that
door, and landing in a world the way already names ends the way there, so a
return by any route (the origin door, a fixed door, a seam) pops it and the
way is never a loop. A door or route whose destination is `$origin` sets a
traveller back out of its last door, in the world it left, as a transfer to
that running instance; when that world no longer runs, out of its first door,
home. A traveller with no way back takes the door's authored `fallback` (a
destinations row and a face), or is refused by name and does what the door's
`onRefused` says, so the engine never guesses one. The window shows the mirror,
since its image would be viewer-dependent and a window shows one image to every
viewer until per-viewer windows exist. The standard spells it `portalOrigin`
(`worlds/standard/portal.puck`), and the moon's frame is one.

**Built: the remote way back.** The record names authorities, never where
they are reached. An origin door whose world runs on no instance of this host
dials only an endpoint the returning world's own admission rows vouch for:
the `endpoint` of the `signsDirectly` pin, or of the exact
`federatedAuthority` row, that names the recorded authority
(`WorldAdmissionEntry.ReachedAt`, read in `TryResolveOrigin`). The address is
then the one every remote destination already uses: an endpoint and the
namespace whoever answers there must prove at the handshake. The rows that
already decide whom this world trusts also say where each trusted authority
stands, so there is no second trust store, and `puck world federate` writes
each peer's endpoint onto the pin it writes. Signed origin records were
weighed and set aside: federation claims are short-lived and wall-clock
windowed, and a way back may be held for as long as a traveller stays away.
The return goes through the same remote reservation and commit a fixed
cross-host door takes, with no second transfer path. The destination answers
the door it sets the traveller down out of as that face's frame
(`WorldTransferReservationReply.CounterpartFrame`), so the returning host
needs no copy of its document. An origin no row vouches for, one that refuses
the return for good, or one that cannot be reached sends the traveller through
the door's `fallback`, narrating why, so a forged record steers no host into
dialling anywhere.

Whether the world a return or a fallback reaches lands the traveller is
custody's question, decided in
[every arrival is decided by custody records](worlds-and-federation.md#every-arrival-is-decided-by-custody-records-at-one-door).
A world lands a traveller it minted only from the custodian its own record
names, and a traveller it did not mint only from the world that minted it. So
a fallback lands a traveller the fallback's world minted, or one the sending
world minted, and refuses any other: a traveller from a third world is a
chain, which no world lands until custody is signed. A refused fallback
leaves the traveller where it stands, the door does what its `onRefused` says
(the standard's door turns the traveller back as a mirror), and the refusal is
narrated. The moon's frame shows it: a traveller from the world-link lab
whose lab has stopped is offered to the debug world, refused there, and stays
on the moon. That door is designed and not built. What is built is the
escrow's departure table (`WorldTransferEscrow.Departed`), which records that
an incarnation left and at what epoch, binds the return to no custodian, and
lands any traveller that does not call itself a return.

Designed, not built (the engine lacks each piece named here):

- **The return verb.** `portal.return [all]`, the menu's or a companion's
  "return to where I came from", reading the same record (one hop back, or the
  bottom for all the way home). It needs an arrival the commit does not yet
  express: a traveller that stands at no door crosses no source face, so it
  would be set down standing out of the origin face the destination answers
  (its `CounterpartFrame`) rather than mapped through a pair.
- **The federated portal group.** A hub world owns a membership row (one row a
  member: its world identity, its arrival face, its title and note); each
  member joins by the standard agreement with the hub (`agreement.puck`: the
  member offers, the hub grants, the membership stands while both do) and
  follows the hub's membership row (`WorldStateFollow`), so membership is
  mutually agreed and every member reads the same list. A library entry
  `portalGroup(hub, group)` names it; at runtime the routes' entries after it
  are the followed members, so a join or a leave reaches every member portal at
  the tick the follow adopts it, and a door whose route named a member that left
  takes its fallback. Missing: routes whose entries come from a row rather than
  the document (today `WorldFaceRoutes.Entries` is document data, compiled once
  per revision), and destinations minted at runtime for a member's world
  (references to remote owner-named worlds exist, `WorldReference.Owner`/`World`;
  minting a destination row from a followed value does not).

## Creatures and scale

**Creature collectives are authorable local laws**, not a prescribed group
lifecycle: solitary creatures form packs, split into overlapping subclusters,
reunite, and leave; explicit orders remain possible; sharing a route is an
optimization of chosen behavior, never a reason to force membership. Ground
travel uses the body's tangent plane; airborne and in-medium travel use three
dimensions.

**Relationships are directed, contextual, author-named numeric dimensions.**
Affection, source reliability, and perceived competence do not collapse into
one score; a creature may follow a capable stranger it dislikes. Perception
and memory are distinct from world truth: observations and claims carry
provenance, repeated reports of one event are not independent evidence,
private intent is not disclosed, and impressions and salient episodes have
authored retention. Personality has authored baselines, bounds, plasticity,
and optional recovery.

**Decisions filter inadmissible options, then score them**, with deterministic
or reproducibly weighted choice and commitment and interruption rules; choice
randomness is local to the decision. Authored cadence and deterministic work
budgets bound sensing, deliberation, and candidate inspection, so memory size
never means scanning every remembered individual.

**Engine primitives stay a closed declarative vocabulary**; arbitrary policy
stays with addons rather than a second scripting language inside state.

**The acceptance workload is a requirement, not a measurement:** a few
thousand creatures densely packed on ground or in water at 60 FPS on the
RTX 2060 and RTX 4070 and 45 FPS on the Steam Deck (the [frame-rate
bar](rendering.md)), every frame at the highest quality,
verified by actual world runs and rendered whole-frame cost.

**Five tracks, no sixth.** Track 5 aims at the reference game's design from
the start, so its rule primitives land with the content that proves them; a
horizontal "content later" track would add a lane without a capability. Two
thin prerequisites hold: the canary runner gates the frames proof, and the
entity-address type gates the ghost records.

**Envelopes are sized analytically, never by sweeping the sample worlds**,
which describe today's content rather than what a world may declare;
`FixedMassProperties` is why, since inertia scales as the fifth power of
extent against mass's third.

**`WorldHandle` is never reused as an entity identity.** It is a capability
designation stamped with principal and capability, an authority identity.

## Groups

**A group is a relationship with one authoritative home.** An official
coordination world, an ordinary service-owned authority in the existing silo
with no scene or population, holds the live group and request rows; one
logical coordination authority per matchmaking trust domain; no world, timer,
grain, or database per group. The dungeon's authority owns capacity,
progress, and admission independently; the leader hosts nothing.

**A member identifies a verified player-owned world**; a live connection maps
that identity to its session principal, and reconnecting changes the binding,
not the membership. `WorldAuthorityIdentity` is a storage key, not proof; a
body incarnation, display name, or OAuth subject is not a participant
identity. Local members and verified members are an explicit union, and
official matchmaking requires a verified identity for every participant.

**Friendship, family, guild, and party are illustrative authored kinds**, not
engine sections; a participant may belong to several flat groups; a role
constrains eligibility but cannot select a group; blocks are separate
refusals, not a kind. The issuing authority owns the live roster and an
identity-world claim is its revocable projection. Persistent groups do not
need their founder, which implies neither self-ownership nor a guild bank.

**Management roles and activity roles are separate contracts**, and
acceptance is always the named participant's own authenticated action; an
administrator cannot manufacture consent. The founder leads a manual party;
an automatic run group takes the first willing member under a stable
ordering.

**Matching is a pure, bounded function over an immutable revisioned
snapshot** that does no storage, authentication, networking, mutation, or
allocation. Hard eligibility, trust, blocks, and content compatibility never
relax with time.

**Storage stays `IWorldAuthorityStore` and `IObjectBlobStore`**; no Redis,
Cosmos, party mirror, or new package (a new matchmaking or groups project).
Memory holds indexes and scratch; accepted membership, roles, requests,
credit, consent, claims, and outcomes persist. An ETag compare-and-swap does
not stop an old authority from writing again, so the activation epoch stays at
the single root publication and no separate epoch blob is introduced.

**Operational decisions are non-rewindable live decisions** with recorded
replay observations; authoring undo never resurrects consent, releases a
committed assignment, or repeats a destination effect. Service deadlines use
the host clock and `TimeProvider` through revision-checked expiry observations;
the reducer never reads the wall clock and replay never re-evaluates a
deadline. Group and operation ids are never reused; deletion is a later
idempotent operation that keeps the evidence an outstanding transfer needs.

**Foundation before finder.** Units A, B, and C and their integration
complete before any finder slice ships; an engine field earns its place when
authorization, destination resolution, or ownership must consult it. The
present ceilings of 128 groups and 64 members cannot silently become the
service's capacity contract; they are re-derived with the priced ceilings and
raised only with memory, wire, and load evidence.

## Agents

**Operator and Participant are separate authority surfaces.** Participant has
no exec, files, framebuffer, or session tape: recording commands open paths
and devices without consulting a principal, and replay commands manage the
tape directly. Operator uses Console identity and the full command registry
without an MCP allowlist. The host authorizes the selected profile; tool
arguments cannot switch profile or supply a principal.

**`Puck.Mcp` is an optional extension over `Puck.Hosting`** with no World
dependency; CLI installs it in the existing silo; the Function App owns
onboarding.

**Live authoritative mutation and offline document persistence never bypass
each other's admission.** A save persists a validated candidate and does not
imply installation; a live mutation does not imply a save.

**Delegated credentials never fall back to a broader host identity.** OBO is
request-confined, obtains a distinct downstream ARM token, and forbids token
passthrough and CLI or managed-identity fallback in the delegated profile.
App-only callers get one mode, not a separately specified one.

**The external caller is authenticated separately, then resolved to an
admitted world principal and body**; a cloud subject is never cast into a
body or seat.

**Both transports pin MCP 2026-07-28**, never an old handshake labelled
compliance.

**A still has a direct success path through the render owner's request
completion** (`FrameCaptureRequest.Completion`), not a file's existence or a
pending echo; one pending request, arbitrated on the owning thread.

**The rule-cost report returns `WorldCostReport.Generate`'s facts intact**; the
console reads it through `world.budget.rules`, and calibration stays out of the
adapter. `world.cost` is the editor's per-placement verb and not this report.

**Submission is distinct from execution.** Queueing a simulation command
returns no verdict, so receipts carry correlation through deferred dispatch;
the adapter distinguishes invalid, denied, stale, busy, unsupported, timeout,
submitted, completed, and unknown; cancellation never rolls back dispatched
work and is never followed by an automatic retry.

**Affordance reads stay advisory** until a game needs a revisioned snapshot at
the owning seam.

## The chase camera

A third-person chase camera meets rooms narrower than its boom: a lift car, a
switchback stairwell, a low soffit, an inside corner. The decision is how it
trades four constraints: staying inside the room, keeping the avatar readable,
preserving the look direction that drives movement, and avoiding jumps or
looming motion that cause disorientation. The owner's direction: feel is
worked out in Puck expression. The engine's part is a mechanism, a `Clearance`
camera-program operation
([Chase eye clearance](../../src/Puck.World/README.md#seat-controls-and-camera-authoring)).
It probes the room and offers wall cutaway and body fade, with every number an
authored, bindable parameter. The modes below are authored cases of the
standard template (`chaseCamera` in `worlds/standard/camera.puck`, which an
avatar expands with its own body offsets), chosen by the player's preference
row, and never engine modes or constants. The values below are the template's
starting values, which any author tunes or replaces in `.puck`.

**Heading is never deflected.** Orbiting the camera away from a wall is
eliminated: under camera-relative movement it bends the player's path and
fights the look stick. Every mode shares one heading-preserving foundation: a
sphere-cast pull-in along the boom (`EyeRadius` 0.3 m), a bounded rise over the
head, and critically damped easing with an inward `SurfaceSkin` clamp. None of
the three suffices alone when the room is narrower than the avatar's keep-out
radius or a waist-aimed boom shortens to fill the screen with the avatar's back.

**The default is target shift with a character fade** (`fade`). As geometry
shortens the boom below a comfort knee the look target migrates from the waist
toward head height, and as the eye nears the target the avatar's stamp fades
from solid to hidden. It avoids the failures with the strongest evidence:
forced yaw swings, exposing the void behind a thin wall, and losing the room
ahead. **Target shift with a near-plane cut-away** (`cutaway`) keeps the avatar
fully opaque and advances the near plane to the wall face on its side; it is one
toggle away, for inspecting the avatar. Fixed camera volumes and occluder
dithering are supplementary, not general: authored volumes cannot cover
arbitrary authored geometry, and dithering handles thin occluders between eye
and avatar, not a boom longer than the room.

The owner confirmed this choice. Confidence is
moderate to low that `fade` is also the most delightful, because no source
compares player preference between fade and cut-away; the owner's side-by-side
playtest in the lift and the stairwell settles it. The three-up `camera-compare`
layout that makes that playtest a one-minute job is tracked in the
[open items](../plans/open-items.md#work-packets).

**First person is a state-driven view, never a collision response.** It is
modeled on the Metroid Prime morph-ball transition: a deliberate state the
player or world enters (a first-person toggle, an inspect or focus mode, flight,
piloting, a size change) triggers an eased pull out of the head or into it along
the view direction, over roughly half a second, with heading preserved. The
avatar's stamp is hidden in that seat's view while the eye is inside the head
shell, the HUD and controls follow the view, and in tight spaces authored camera
volumes take over where a reactive boom would fight the walls. The automatic,
collision-driven transition stays a supported option, not a discarded one:
authorship, player choice and debug needs rule. An author sets which triggers a
world allows and its default, the player may override them, and a debug toggle
forces any mode. It is never the default chase mode, because uncommanded
transitions between a 4.2 m boom and the eye cause optical looming and hide the
avatar's feet at ledges. When automatic is chosen it carries hysteresis:

- Entry dwell: collapse from the minimum third-person distance (0.6 m) into
  the eye only after geometry has held the boom below 0.85 m for 0.20 s, or at
  once when the room is under 0.25 m.
- Exit hold: stay at the eye until the room behind the head exceeds 1.35 m for
  0.15 s, then ease back out on `camera-boom` dynamics.
- A modest field-of-view widening (0.96 rad to 1.12 rad vertical) pairs with the
  blend, and the avatar's stamp hides inside 0.45 m.

**The standard template's values.** `chaseCamera` authors the two modes as the
programs `<rig>-fade` and `<rig>-cutaway` in `views.programs`, each an `orbit`,
a `lookAt`, a `clearance` op, the lens, the `camera-boom` ease and the
first-person eye. `views.seatRig` is a `selectProgram` keyed by the
`cameraClearance` state row (the player's preference, `Fade` or `Cutaway`,
written live by the standard's `camera.clearance` command). Each `clearance`
parameter below is a literal or a `state.<row>` binding; `world.view.camera`
reads them back as the frame resolved them.

| Parameter | Where authored | `fade` (default) | `cutaway` | Purpose |
|---|---|---|---|---|
| preference | `cameraClearance` state row; `chaseCamera`'s `clearance` (0 or 1) seeds it | `Fade` | `Cutaway` | Which case the seat rig selects. |
| `distance` | each case's `orbit` op | 4.2 m | 4.2 m | Unobstructed rest boom, scaled by `liveScale`. |
| `pivotOffset` / `targetOffset` | each case's `orbit` and `lookAt` ops | `[0, 1.0, 0]` | `[0, 1.0, 0]` | Rest look target at full boom length. |
| `cutaway` | `clearance` op | 0 | 1 | One keeps the body solid: the eye stays out of the body, a boom no rise clears goes up and over at `maxRise`, and the near plane cuts away the walls between. Zero keeps the room, the eye level and short of every wall. |
| `closeTargetOffset` | `clearance` op (`chaseCamera`'s `fadeCloseTarget`, `cutawayCloseTarget`) | `[0, 1.74, 0]` | `[0, 1.55, 0]` | Target interpolated toward, in the `lookAt`'s axes, as the boom fraction falls from `closeTargetStartFraction` (0.6) to `closeTargetFullFraction` (0.2). |
| `maxRise` | `clearance` op (`fadeMaxRise`, `cutawayMaxRise`) | 0.35 rad | 1.1 rad | Elevation added above the rest pitch when the keep-out blocks a level pull-in: past the body in cutaway, past `minimumBoom` in fade. |
| `eyeRadius` | `clearance` op | 0.3 m | 0.3 m | The sphere the eye keeps clear of geometry and, in cutaway, the body. |
| `surfaceSkin` | `clearance` op | 0.1 m | 0.1 m | The nearest the eased eye's centre comes to geometry along the boom. |
| `minimumBoom` | `clearance` op | 0.35 m | 0 | The shortest boom kept where the room allows it, rising if it must. |
| `fadeStart` / `fadeEnd` | `clearance` op | 1.25 m / 0.45 m | 0 / 0 (never fades) | Dither-fades the avatar's stamp as the eye nears the target. |
| `nearMargin` | `clearance` op | 0.05 m | 0.05 m | How far short of the body the cutaway's near plane stops. |
| `retractionSkin` | `clearance` op | 0.05 m | 0.05 m | How far short of a hit the probe reports the room. |
| `obstructedTargetSkin` | `clearance` op | 0 (never skips) | 1.1 m | Where the sweep starts when the target is inside geometry (a portal frame round the pivot). |
| `dynamics` | each case's `dynamics` op (`camera-boom` row) | `f: 4, zeta: 1, r: 0` | same | Critically damped ease on boom fraction, rise angle and target blend; wall contact clamps at once. |

**A seat's view of a station is a camera program a state cell selects.** A
bench, an instrument or a desk needs the camera to lean in while a seat works
it, and the board view already did that for a tabletop, in engine code that
fits a board's footprint. Giving every station a board topology, or adding an
engine framing per kind of station, was rejected: where the eye stands is a
look, and the rules that seat a player are the document's. So a `views.framings`
row names an authored camera program and a condition read from state, keyed by
the seat's body when it should frame one seat alone, and the seat's camera
eases onto it through the step the board view eases through. The engine keeps
the ease and the selection; the document keeps the framing and when it holds.
The board view stays engine-fitted until a camera program can fit a footprint.

**A camera program's subject is read where the frame draws it.** The owner's
aim is an in-world camera operator: a camera that rides or follows anything
that moves (a body, a prop a body carries, a vehicle, a lift car, another
player) and lags and frames it as a filming character does. A subject read
at its rest pose in the document frames nothing that moves: a prop a body
carries has no rest pose, so its camera stands at the world origin. A second
pose reader for cameras was rejected: the stamp pool, the rigid copies, lights, speakers
and carried screens already read one presented pose. So every subject that
names a drawn thing (`placement`, `entity`, `seat`) is a `WorldAnchor` spelled
as a subject, resolved every frame through the one anchor resolver
(`WorldAnchorPoses`) with the caller's own scope, which each caller hands the
rig when it compiles it (`WorldAnchorResolver`), so no camera can frame its
subject from anywhere else. A moving row's presented root (a carrier, a
shift, a turn) is composed in one place (`WorldTurnedPose.Root`) for every
reader. A subject not drawn this frame holds where it was last framed. A
named camera that rides no anchor stands in the world frame, so its program
naming `reference` is refused: the author names the subject instead. The
operator itself is a body moving under its own program, such as the
standard's companion, ridden as `entity(index:)`, and a program's `dynamics`
eases a named camera's boom as it eases a seat's, so the shot trails a move;
`ridingCamera` in `worlds/standard/camera.puck` authors the pattern, and the
camera-operator lab (`worlds/debug/labs/camera-operator.puck`) proves it.

**A shared screen frames a group by an exact fit, never by a mean.** Fighters on
one screen are unplayable once one of them leaves it, and the mean distance of a
group from its centroid says nothing about its outermost member: one body far
from three clustered ones barely moves it. A group anchor therefore publishes
each active member's bounding sphere (its collider's girth at its live scale
standing on its position), and the `fitGroup` camera op asks the caller for the
smallest distance along the view axis the program chose at which every sphere,
widened by an authored margin, lies inside the frustum at the view's own aspect;
past an authored farthest distance the lens opens instead, up to an authored
widest. Both are closed form: a sphere lies inside a side of the frustum when its
lateral offset plus its radius over the cosine of the side's half angle fits
within the half angle's tangent times its depth, which is one bound on the
distance per side per member, and sliding the aim point across the view to the
group's middle moves two opposite sides' bounds by plus and minus the slide, so
the best slide is half their difference. The frame opens at once and closes at an
authored fraction of its size per second, so it neither leaves a member outside
nor pumps; the distance is always solved against the slide the frame actually
shows. The program keeps choosing the orientation, so a fixed heading keeps the
screen's directions the same for every player. The frame is presentation only
(`SdfCameraGroupFramer`, applied by `WorldNamedCameraFramer` from the one
`WorldGroupAnchors` resolve of the frame); the standard's `groupCamera` authors it
and the group-framing lab (`worlds/debug/labs/group-framing.puck`) proves it.

## Tabletop

**The game station is the table, and its board is a holodeck** (the owner's
direction). The multi-game station (`worlds/standard/game-station.puck`) is
where the worlds play board and card games. When it shows a game that uses tokens,
its board materializes that game's tokens as real bodies (the standard chess
set, `worlds/standard/games/chess/pieces.puck`; the deck's cards): players pick them
up, set them down and knock them over, and the game is judged from where they
physically settle. When the game changes or ends the tokens dematerialize, so
the board is dynamic and ephemeral but physical while it stands. The old
physical chess table is retired with no side-by-side comparison kept, and the
single-purpose game displays retire as the owner migrates them.

**A board's glass reads the codes its rules keep.** A point, ring, button or
line that changes colour is a paint listing its inks, whose colour names the
whole-number cell the game's rules already write (a ring's code, a chair held,
the game browsed), so the paint takes the ink that value numbers
(`PalettePaintDocument.Inks`). No rule copies an ink into a Text row: such rows
cost a text slot a cell at every station, a second write each time a code
changed, and a lookup row every station's rules read. One cell may light many
paints, each listing its own inks: every pip of the chooser reads the browsed
game, lit only at its own place.

**The web and the phone are entry points to Puck (the owner's rulings).** Anyone
may play there. Each card game is playable on the website and on a phone on its
own, solo or with others, under the same rules as the gallery's stations: the
same `.puck` modules in the same engine, never a reimplementation. A web or
phone player sits at the same table as players in the engine when the table's
rules allow it, so one game can mix players on all three. The website's game
pages start the Puck companion app, which grows into a full app in the direction
Zelda Notes points: the game publishes a player's play and the app reads it, and
the app grants what a world then redeems. [The web and phone plan](../plans/web-and-phone.md)
builds it.

**A phone's presentation is first class (the owner's ruling).** A game's phone
presentation is designed as if the phone were the player's only view of Puck,
with the same rules and the same look as the station, so a player who plays
chess in the gallery is at home playing it on the phone. The owner's words:
"Imagine Puck chess, but designed first on the phone. Same rule engine, same
aesthetic, but the UX/UI is designed as if the phone/web is the only viewpoint
the user ever has." The phone is one more perspective on the table, as
[one world, many perspectives](#the-game) rules, and the seamless move between
the web, the phone and the engine is the experience being built.

**Both clients are first class, and the move between them is seamless both ways
(the owner's ruling).** A player at a table in a browser and a player at a
station in the engine each get a quality game: neither client is a reduced copy
of the other, and each is judged on its own devices (the engine on the frame
bars, the browser on the Pixel line). Seamless runs in both directions. A web
player and an engine player sit at the same table and see each other's play as
it happens, and a game moves between the clients either way: a hand begun on a
phone continues at a gallery station, and a game begun at a station continues
on the phone. The owner's words: "Make sure both web browser users and in-engine
users have a quality game experience; seamless in both directions."

**Stations show live games (the owner's ruling).** A station nobody is using may
show other players' games in progress as its idle play, wherever those players
sit, when its author wants that.

**The phone client is prepared for the Pixel line (the owner's ruling).** The
web and phone client is designed, laid out and judged on Google's Pixel phones in
Chrome on Android: a portrait viewport 412 CSS pixels wide at a device pixel
ratio of 2.625 (the Pixel 8 reports 412 by 915, the Pixel 9 412 by 923 or 924),
so the standard's phone presentations author that width, and the play checks
measure on a Pixel.

**Who may sit, play and watch is authored (the owner's ruling).** Whether a
table can be watched, who may join it and whether its hands are open are rules
of play the player, the group and the table author, each with a neutral engine
default; the engine decides none of them.

**A game's phone presentation is a module beside its station.** Both clients
play one game and draw it differently, so each game carries a second
presentation module beside its station module: a UI tree
([the UI decisions](ui.md#one-tree-as-presentation)) laid out portrait-first.
Its root belongs to one admitted seat: it reads the table only as that seat's
disclosure admits, so every paint, label, node id and image it produces comes
from that view, and a back it is shown carries a presentation identity (its
place in its pile) that names no card. Its controls act as that seat and no
other, through the one command path every activation takes. A presentation that
shows which moves are legal reads the predicate the game's rules already hold
(`crazyEightsMayPlay`) through the rules, rather than working legality out
itself. It shares the standard's look by reference (the station's palette and
inks, the deck's faces, the chess set) and authors its own geometry. A creation
reaches it as an image, a product of the shared bake drawn from an authored view
under authored lighting with a neutral default: a derived product
([decision](engine-design.md#a-derived-product-is-a-cache-never-the-truth))
keyed by the creation, its palette, the view, the resolution and the deriving
code, which the official build publishes and a browser derives again on a miss,
the published copy holding no authority over the result. Meshes follow when a
presentation needs moving viewpoints or bodies, and no presentation evaluates a
signed-distance program per pixel in a browser. Weighed and refused: a
hand-written page per game, which would put a game's layout and look where no
author can reach them and grow a second interface system
([the code reading](../plans/web-and-phone/research-presentation-code.md),
[the second family's](../plans/web-and-phone/research-presentation-codex.md)).

**Reversi is rebuilt on the game station** (the owner's ruling).
"Reversi as well, despite previous ruling." Its rules and physical discs
live in the [standard](../../worlds/standard/games/reversi/station.puck).
Alchemy stays let go, with its table and documents in
[`experimental/debug-world/`](../../experimental/debug-world/alchemy.md)
as prior art. Go was rebuilt on the game station in an earlier ruling.

**The pieces are modules an author composes** (the owner's direction), each
named for what it does and usable without the others: game rules independent of
presentation (the standard's chess rules, `worlds/standard/games/chess/rules.puck`,
the card games in `worlds/standard/games/cards/`: Klondike and FreeCell over one
deck, the collection that switches a table between them, and Hearts with each
seat's hand hidden from the others);
the physical reading of a game (the chess rules' physical judge, which reads each
piece's square where its body settled, and the station's play over the bodies,
`worlds/standard/games/chess/station.puck`); geometry (the chess set, the deck's faces,
the station's board paints and slot graph); the holodeck pool and its
materialize and release lifecycle (`worlds/standard/holodeck.puck`); and the
station shell (menu, chairs, glass). The holodeck knows no game, and a game's
rules know no holodeck: the game's cells are the truth and the pool stands each
body where its cell says, so the station composes the rules, the pool and the
shell, and an author can take the chess rules onto a board of their own or the
holodeck under a game of their own.

**A game joins a room of stations as one record.** A world's set of stations
once named every game in a dozen places (its state, its placements, its
prototypes, its board paints, its rules before and after the stations' own, its
commands, its body count), so a new game meant editing every world's set and a
missed place failed only when that game was shown. Each game's station module
now hands over one record (`worlds/standard/game-station-set.puck`'s
`gameStationGameOf`): the chooser's fields, the bodies it stands, the shared
kits it stands on, its board paints and the templates of its world part, its
rules of play and its play at the glass, a template held in a record as the
language holds one. One generic set expands any list of records, each kit once,
and sizes the population from the records' bodies. A catalog is a list of
records a world may override field by field. A generated catalog, built by a
tool from each module, was weighed and rejected: the record is already the one
generating definition, written where the game is.

**A holodeck body is an ordinary inhabitant whose count is a cell.** Each pool
body is an inhabited placement whose count is a cell over a one-sample disc,
so the population admits and retires it as the cell moves and `placement:<id>`
names it (`WorldPlacementInhabit.StandsOneBody`); no new engine body lifecycle
was built. A pool's bodies share one admitting cell (`WorldPlacementInhabit.Pool`),
so a game switch is one write however many tokens it stands, and a body's own
count serves the token that leaves alone (a capture, a look change). A
materialized body takes the population's highest free slot, so a
pool never renumbers a fixed-count inhabitant, and a world sizes its population
for the largest token game each station hosts. Options weighed: a respond swap
on an inhabited placement (refused by the engine, and a body's look is its
look row, not its placement's prototype), a fixed pool per piece kind (breaks
the judge's one placement a token) and the station's former glass tokens
(placements with no body, which nothing can knock over). A token whose look
changes while it stands (a queened pawn) wears a look read from a Text cell and
is asked for afresh, so the presentation reads the new creation at its
admission.

**An illegal arrangement is put back, not left standing.** On the holodeck a
set-down and a knock are judged alike from the settled board, and an
arrangement judged illegal is restored to the last legal one: the cells are
written back and every body stands on its square again. A legal arrangement a
player reaches by pushing pieces is accepted as any move is.

**Both document ceilings are structural, so a collision widens them.** The
tabletop, rigid-fidelity, and cards lanes each fit under `StateCapacity.MaxRows`
and the tick's rule budget (`WorldRuleTimePricing`) alone and sum past both when
merged; the answer is to widen the ceilings rather than cut a lane. The rule budget
is a priced allowance the [state and language](state-and-language.md#capacities)
decisions own, and the code owns the constants; this records what the collision
proves, not what a constant should be.

**A deliberate, already-recorded content change may move a replay hash.** Four
independently correct changes combined moved the garden and frozen replay
hashes; the guarantee is self-consistency at the new mapping, never that
combining correct changes leaves a historical hash standing.

**Residues:** the pair domain over rows is a pool of pairs, owned by the
language's S7; a plane-native make and unmake is deferred until a game needs
deeper search than match, push, write, and undo give; the vertex-configuration
grower and the long-permutation reduction operand are deferred with the games
that wanted them.

## A player, an avatar and the suits it wears

The owner's ruling: the standard's default character stands for a player and their standard controls, the avatar varies
by player choice, each player has their avatar, avatars regularly wear suits, and one avatar may own several. So a player
is not a character document. The standard's player module (`worlds/standard/player/player.puck`) reads three contracts
and nothing else:

- **A form** is one way a body stands in the world: its kit and look rows, its capsule, its pace and step, the actions
  it grants with their tuning, the camera's offsets on it, and for a suit its worn screen's mount and glass slots.
- **A suit** is a form worn over the avatar's body, selected by the value of the body's `suit` register. What it grants
  is its action list (thrusters a jetpack, gloves a climb), never a kit authored beside it.
- **An avatar** is a body form, the suits it owns, the one it is born wearing and its companion's offset.

The module authors the kits, the registers the actions use (once), the `form` selectors the worn-suit register drives,
the suit switch, the chase camera, the play layout and the companion. Given the kinds of companion a world offers
(`player(companions:, granted:)`), it also authors the menu and the companion roster, so a player has them whatever
avatar it wears and no avatar document authors either. Switching suits is a register write, so a
rule, a replay, the console and a crossing switch it alike, and a world that reads more than the suit (noclip, a craft)
refines the `form` selectors by name. An avatar or a suit authors no world setting: light, air, floor, gravity, bodies
and spawn points are the world's (the debug world set's settings are `worlds/gallery/set.puck`, and each world of the
set stands its own floor and spawn points).

An avatar is built from one of the standard's kits by a character record. The humanoid
(`worlds/standard/avatar/humanoid/`) is the kit for a person-shaped avatar: its head, unsuited form, rig and the wearer
it is inside a power suit, beside the power suit's equipment kit (`worlds/standard/equipment/`). A character record
names its appearance, its unsuited form, the power suits it owns with the equipment set and colourway each is built in,
the colourways it may wear at runtime and how its moves play. `humanoidCreations(character, companions)` writes every
creation, look, row and rule the record needs, and `humanoidAvatar(character, creations)` is the avatar the player module
seats. The standard ships a default character (`defaultCharacter` in `worlds/standard/avatar/default/character.puck`):
the gallery and the labs seat it, and the character creator starts from it.

The engine's C# tests cover engine concerns only. `.puck` content, the standard's kits and characters included, tests
itself with its own `test` blocks, which `puck test` runs, so no C# test loads a gallery, debug or standard world.

Every action is one value of one shape (`worlds/standard/player/actions.puck`: holds, shaping, held pace, programs
keyed by the action's own channel, registers, a restore and the hook register its avatar animates it by), so a new
action is a function, and an avatar reads only its hook. A context that runs an action as world rules (the lock-on
context's lock and strafe) is named by an action that carries only its hook, never a second implementation.

The mantle is an action, as sprint, jump and the jetpack are, and needs no grip: the engine's `mantle` effect proves a
ledge ahead of the commanded direction and a landing past it with the same proof the climb's mantle passes, and hands
the body on at the speed it was commanding, so a run carries over the edge. A ledge is a face whose own top stands
higher than the body's step: a face its step clears is a step, so a stair is walked a riser at a time however steeply
its treads rise over the mantle's depth. The anticipation and the pull are the
avatar's pose over the action's `mantling` timer.

An avatar module carries presentation programs and never world rules (the owner's ruling). Its programs read the body
registers and dynamics rows it carries, plus whatever the host world shares for presentation (its clock, weather and
audio). They run where the avatar is viewed, costed under the host's admission envelope, and write only presentation:
pose easing, blinks, tracking, idle motion, foot placement for its own proportions. A host never runs a visiting
avatar's program against its authoritative state, so its simulation and state hashes never depend on foreign code, and
a host that admits no foreign programs still shows the avatar driven by its declared dynamics. What an action does to
play stays with the host's controls: a module supplies an action's parameters and its animation, never its logic. If a
feature later needs an avatar to carry state of its own between worlds (a charge, wear, a pet's hunger), the extension
is a host opting in to rules that write only that avatar's own registers, while the host's rules decide what the state
does in its world. Rules that write host state are not admitted from a module.

### Power suits and equipment

The owner's rulings, made ahead of the character creator and the first power-suit sets:

- **An avatar's suits are power suits.** A power suit is a chassis the avatar steps into, with the avatar's own head
  showing in its helmet. Any humanoid avatar wears any power suit by supplying that head.
- **Equipment fills equipment slots, four for now:** head, chest, legs and back. The count must stay cheap to raise.
  One list in the standard defines the slots, and everything else derives from it: the body registers that hold what
  each slot has equipped, the choices on the power suit's look, the avatar's export and the character creator's rows.
  Nothing in the engine or the standard names a particular slot. An item may cover several slots, so splitting a slot
  later leaves existing items working until they are sculpted again.
- **Equipment composes at runtime**, never as one baked prototype per combination. A colourway does too: a suit's
  palette and its items' paints name colour roles (`@primary`, `@primarySeam`), the suit declares the colourway it is
  built in as its named colours, and another colourway is an attachment of colours alone, so a colourway switch recolours
  every plate and paint and bakes nothing.
- **The equipment kit lives in the standard** (`worlds/standard/`). A character such as the standard's default character owns sets
  from it.
- **The engine stays generic.** Equipment is the standard's vocabulary, built on the engine's creation attachments: a
  look builds its creation from a base creation plus attachments, each chosen per body by a body register's value, and
  proven at compile time to compose in every combination. The character creator's appearance choices, a vehicle's
  swappable parts or a creature's variants use the same mechanism under their own words.

### The words

Each word has one meaning, in code, documents and console verbs alike.

| Word | Means |
|---|---|
| Player | The person at a seat. |
| Character | What an account mints and the character creator makes: a name, an avatar and the equipment it owns. In `.puck` it is a character record a standard kit builds the avatar from; the standard's is the default character. |
| Avatar | The person a character appears as: its appearance and the forms it can take. |
| Appearance | The choices the character creator edits on an avatar: face, hair, skin and proportions. |
| Form | One way an avatar stands in the world: its kit, look, capsule and actions. |
| Unsuited form | The avatar outside any power suit. "Body" means only the engine's simulated body. |
| Power suit | A form the avatar steps into: the chassis with the avatar's head in its helmet and equipment in its slots. |
| Wearer | The avatar inside a power suit, which supplies the head, skin and hair colours, and proportions. |
| Chassis | The base every power suit shares: its bones, its rig and the plates no slot replaces. |
| Bone | A named shape of a creation that attachments and worn screens ride. |
| Equipment slot | A position on a form that one item fills, named for the body position, never for the item. |
| Equipment item | One thing that fills a slot, named for what it is: an open hood, a bell jetpack. |
| Equipment set | Items made to be worn together, such as the bell set. |
| Colourway | One set of colours for an item or a set. |
| Grant | An action an item gives the form wearing it: the jetpack grants flight. |
| Attachment | The engine's mechanism: a creation that rides another creation's shapes, chosen per body. |
| Piece | A plate that separates when a form changes or takes damage (the engine's `piece`). Never an item. |
| Kit | The engine's way of moving (`WorldKit`). Never a set of equipment. |

## Time dilation fields

The owner's rulings:

- **A field is cast by a player and stays where it was cast.** It slows the
  local time of what is inside it. The first ability is a personal field that
  forms around its caster like a force field. The caster keeps normal time
  inside their own field, and so does a machine the caster operates, so a game
  played at a station inside the field runs at normal speed.
- **Every quantity is authored.** Radius, slowdown, duration and cooldown have
  sensible defaults in the standard package, an author can tune each one per
  target, and a target can resist the effect in part or in full.
- **Two puzzles on the gallery's play floor use the field.**
  - **The solo puzzle** is the field's diegetic tutorial. What it teaches is
    that the field acts on the game world and can solve puzzles there. A small
    player slipping through the nets on level 1 is not a gap in it but the
    small player's own lesson: they escape through the mesh and learn that, at
    that size, they can use the mouse holes, such as the little house's door on
    level 1's north gallery (`worlds/gallery/building/mouse-house.puck`). A floor button sinks
    under a player and opens a nearby net while it is held. Released, it rises
    over a window too short to sprint through before the net closes. A field
    cast over the button slows its rise enough for an average player to make it.
  - **The group puzzle** needs five players on a set of tiles at once, so a solo
    player cannot solve it. Solving it unlocks the Humble Gaming Deck cartridge
    Moth Valley (`worlds/gallery/cartridges/deck/moth-valley.hgd.puck`) on half
    the gaming devices for a short tease. A field cast at a device keeps that
    device's unlock open for 15 minutes. Working out to do that is the
    puzzle's social second half.

The standard field writes each body's [local time rate](../reference/physics.md#a-bodys-local-clock)
from its current position and the active fields. Stationary puzzle timers use a
closed form over world seconds. Their clocks rebase when a field starts or
ends over them. "Tuned per target" is read as the
field taking the tuning of the targets it is cast at (the least slowdown, the
longest duration and cooldown, each target's own reach), which is how a field
cast at a device holds its unlock for fifteen minutes and keeps its caster from
spending it elsewhere; resistance eases a target's rate toward normal. "A machine
the caster operates keeps normal time" is about the emulated machine, which no
field slows yet: a device's unlock is the room's timer and slows with the room.
Every player casts, a visitor as a seat does, one field at a time, into a world's
fixed number of field slots (`timeFields`' `fields`): a field's rules unroll over
the slots, so their work follows the fields that may stand and never the
players a world admits, and a cast while every slot stands casts nothing.
Keying the fields by caster was weighed and refused: it unrolls every rule over
every player's body and meets the rule compiler's expression and local
ceilings at a few dozen players.

## Play expressions

A play expression is a way of playing defined first by what the avatar's hands
and body do, and only afterwards by what that does to a number. The owner named
three, each chosen for the engine systems it loads: the bard (a worn wind
instrument and dance fighting on the world's beat,
[instrument and dance play](../plans/instrument-play.md)), play by solving and
play by calculating. The last two are handles for ideas, not a literal healer or
a literal spreadsheet; which one harms, protects or heals is not asked, and the
picture of the avatar doing it comes before the gameplay. The owner's words on
the other two: "puzzle-healer, and spreadsheet-mage. These are not literal,
just the most abstract + direct way I could think to express the concept.
Solving puzzles or maths or riddles, who knows to do damage, tank, heal,
whatever. We don't have to decide the exact mechanics or which does damage or
heals, etc. We just have to come up with the avatar interactions for now and
work out the gameplay once the engine is capable of expressing such things."
And: "we have to figure out what they even mean", with the owner's examples of
where the answer might lie: "a much more refined and improved actiony version
of the alchemy game"; "what might work in a group setting"; "maybe each class
has their own instrument/toy/tool/totem"; "maybe players mix and match, their
class is a result of the current configuration". An ideation round put four
questions to the owner.

**What the owner chose** (the owner's rulings):

1. **Both, mixing first.** Action alchemy is built first, on the ground and the
   Alchemy table; fitting (something broken as a shape, a piece turned until it
   fits and pressed in) follows as a second expression, and its design
   (geometry that changes on a body during a fight, with contact reading the
   change) opens as a design lane once the bard's first wave is under way.
2. **The player does the sum.** The player watches, reads the pattern and
   commits a position, and may be wrong. Forecasting moving bodies is not
   required of the engine for this expression.
3. **The middle ground on the beat.** Every tool may answer the world's beat;
   only the bard must. The bard is the group's hub without being required.
4. **Table play leaves the table.** Cards and boards enter the fight, so hidden
   information among many moving players is a forcing function: the dealer
   expression joins the build order after fitting and alchemy, and the
   [withdrawal chokepoint](../plans/disclosure/withdrawal-chokepoint.md)'s build
   is a dependency.

The order the expressions are built in, by what each forces the engine to
become, is open work and lives in
[instrument and dance play](../plans/instrument-play.md#the-play-expressions).

## The owner's answers on the debug world's composition

- **The avatar studio stays a pavilion on the south-east lawn**: a photo area
  for visitors that happens to be a studio. The owner's rule for the whole
  world is that most of its features are debug tools disguised as
  architecture.
- **The stream follows a centre-west course** to the pool (the lead's call,
  which the owner deferred). Its condition is that it forces the water
  interactions properly: swimming and buoyancy in the medium, flow and spill
  across basins, depth read by regions, and bodies and creatures meeting the
  water at the bridge, the banks and the pool. [The water plan](../plans/water.md)'s
  checks cover each.
- **Tree variety:** several families that are interestingly varied and
  distinct, not one form or a binary choice. They read as different species at
  a glance, and each family varies in height, crown, lean and palette, so no
  two placed trees look cloned.
- **Time of day varies, and the sun's direction is authored.** The valley's
  light runs through an authored cycle rather than one fixed sun.
- **The avatar climbs:** an indoor rock-climbing wall is a must-have; it stands
  in the nave before the north edge in bay 10 and climbs to level 3
  ([the climbing wall](../../worlds/gallery/README.md#the-climbing-wall)).
  Climbability scales from one wall to a whole world, because the owner
  expects some worlds to be fully climbable. It is authored policy resolved
  from contact, with precedence:
  - a world default (the debug world: not climbable; a fully climbable world:
    climbable);
  - a material or surface class over the default (the debug world's
    rock-wall material is climbable; a climbable world can opt out ice or
    glass);
  - a placement over its material.

  The ability (reach, speed, stamina) stays in the standard's climbing
  action. The engine only resolves climbability at contact, at the same
  per-contact cost whatever the world's default, so a fully climbable world
  costs no more per contact than one wall does.

## Building and digging in play

Players snap authored modules together and dig and fill authored ground through
the same mutation path an author's edit takes. The open work is
[construction](../plans/construction.md)'s.

- **Sockets.** A creation row declares `sockets`: each a named frame in the
  creation (a point and a heading), a `kind` it plugs in as, the kinds it
  `accepts`, how many `turns` a module may take in it, and optional `cells`, a
  lattice of mounting points (a grid is one socket with cells). A socket cell
  holds one module. A socket's `clear` asks the authority to refuse a module
  that would meet a body or another mounted module (its parent and its own
  children apart: their mating is the author's). Every default refuses nothing
  and accepts nothing, so a creation without sockets is what it was.
- **Placing is an attachment.** A placed module is an ordinary placement with
  its parent, its stock solid, and a `mount`: the parent's socket and cell, its
  own plug socket, and a turn. The seat sends `WorldMutation.Attach` with that
  row and no pose. The authority derives the pose in fixed point from the two
  sockets (`WorldSocketMount`) and writes it into the row; the validator
  refuses a mounted row whose pose is not its mount's, whose plug the socket
  does not accept, whose cell is outside the lattice or already held, or whose
  id is taken. An authored mounted row is posed the same way before admission
  (`WorldSocketMount.PoseMounted`), so a document names an attachment and never
  its pose. `Attach` is its own mutation kind so an admission row can grant
  building (`kindMask: "Attach"`) without granting authoring.
- **Digging is a stroke.** A creation row's `dig` makes it diggable: a
  quantum, a box the strokes stay inside, a list of brushes, the material cut
  faces and fills show, how many strokes it holds, and `clear`. The seat sends
  `WorldMutation.Stroke` (cut or fill, a cell of the quantum, a brush); the
  authority appends the brush as a generated shape after the authored ones (a
  subtraction for a cut, a union for a fill), so the authored ground is
  untouched and undo drops exactly the stroke. The creation reinstalls whole
  and rebakes; contact reads the new shapes analytically.
- **One path.** Both kinds compose, validate, journal, undo, redo and reach a
  remote seat as every mutation does. A refused edit never reaches the
  journal, so it leaves no undo depth. Clearance
  (`WorldConstructionClearance`) takes the material an edit adds (a module's
  additive shapes, a fill's brush) as fixed-point oriented boxes and refuses
  the install when one meets an active body's collider volumes, where the
  socket or dig asks; it runs for a fresh edit and for an undo or redo that
  toggles one. The box bounds the shape, so clearance is conservative near a
  rounded module. The validator judges modules against each other with the
  same boxes (`WorldSocketMount.Overlaps`, through the placement spatial
  index): a module on a clear socket that sinks more than a millimetre into
  another is refused, and touching modules stand. A dig's bounds are met on
  the decimals the author wrote (`Puck.Maths.DecimalSpelling`), so a brush
  that meets a bound exactly stays inside it.
- **The ghost.** A held module is drawn in its seat's view alone, where the
  authority would mount it: a rigid copy of the module's own template that no
  world holds (`WorldRigidAssets.SetPreviews`), posed by the authority's own
  derivation (`WorldSocketMount.TryMount`) and tinted by the marks row's ghost
  look (`WorldMarksGhost`), in its refused tint when the seat may not edit or
  the module would meet another (`WorldSocketMount.Meets`, the validator's rule
  for one candidate row).

## Decided here

`replay.verify` claims only what it ran; the Group wire tag and mutation
ordinals are checked against the live catalog; the bridge's affordance reads
stay advisory; app-only MCP callers get no separate mode.

**Compiled rigs and owning-seat pose guesses.** `CreationRig` compiles every
shape writer (swings, slides, pose clips, effectors) once so skinning, motion
bounds, delivery and wake checks read one list through `WorldRigReads`. A
seat's early input guess (`WorldSeatInput.TryLead`) packs into a view-local
pose overlay read only by the owning seat's own view and never enters cameras,
anchors or simulation state.

**Climbability resolves at contact by precedence.** World default
(`collision.defaultHold`), overridden by material or surface class, overridden
by placement (`grip { holdable }`), at constant per-contact cost regardless of
whether one wall or a whole world is climbable.

---

[Decisions](README.md) · [The programme](../plans/play.md)
