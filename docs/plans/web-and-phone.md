# Puck on the web and the phone

Puck's card and board games become playable on the website and on a phone, alone or with others, under the same rules
and in the same look as the gallery's game stations. A web or phone player can sit at the same table as a player in
the engine when the table's rules allow it, and an idle station in the gallery can show other players' live games. The
website's game pages grow into a full Puck companion app. The rulings behind this are in
[the tabletop decisions](../decisions/play.md#tabletop).

**Summary for the owner.**

- **A table becomes a world of its own.** Today each station's game is rows inside the world that stands the station.
  A table world can instead be joined from a station, a browser and a phone, and it is the unit a station watches.
- **The phone draws its own presentation of the same table.** Each game gets a phone presentation authored in `.puck`
  beside its station presentation, reading the same rules' cells and wearing the same look.
- **One client serves the web and the phone.** The engine in WebAssembly lays a table's presentation out, and the page
  draws it with Canvas 2D and native HTML controls ([decision](../decisions/ui.md#drawing-screens-and-mods)). A solo
  table's authority runs in the tab; a table with others runs on a hosted authority the client connects to.
- **Both clients are first class and seamless both ways** ([decision](../decisions/play.md#tabletop)): a web player and
  an engine player share a table (steps 3 and 4), and a game moves between the web and the engine in either direction
  (step 4b).
- **Crazy Eights is the first game.** Its hidden hands, four seats and computer players test bodiless seats, the
  disclosure per player and mixed clients at once. Klondike and the other games follow.
- **The phone is the Pixel line** ([decision](../decisions/play.md#tabletop)); the numbers that count as passing there
  are the owner's ([Open decisions](#open-decisions)).

## What exists

- **The rules are separate from how a game is drawn.** Each game's rules (`worlds/standard/games/*/rules.puck` and the
  card games under `worlds/standard/games/cards/`) play as cells, and its `station.puck` is one presentation of them.
- **A table world's authority runs in a browser tab.** `Puck.World.Browser`'s table host (`BrowserTable`, the `Table*`
  exports) runs the server's own `WorldServer` over a table world, read as one player through disclosure and written
  through the server's submission door. The portal has an adapter that loads, opens and steps one
  (`portal/src/tables/tableSession.ts`) and no page that uses it yet. The official build publishes the website's table
  (`worlds/official/tables/crazy-eights.puck`) beside the official world.
- **Hidden hands are kept per player, not per chair.** The card games share one table library
  (`worlds/standard/games/cards/table.puck`), which keys each hand's reader by a principal written into the seat's row
  (`<game>Seat<s>Of`'s `principal`) by whatever seats a player there, a chair or an admission. The disclosure door
  (`WorldStateDisclosure`) lives in `Puck.World.Schema`, which the browser engine already references.
- **A row can follow another world's row.** `WorldStateFollow` adopts a row another world discloses to this one at a
  tick boundary. Whether it carries a table's pile families whole is unchecked.
- **The UI tree is designed and not built.** [The UI plan](ui.md) designs one retained tree authored in `.puck`, with
  layout, focus and hit-testing as headless CPU work. A phone presentation is a tree of that kind, which makes this
  programme a forcing case for the UI plan's steps 3 and 4.

## The design

### A table is a world

A table world holds one game's rules from the standard's modules, its seats and its policy. A seat is filled by a
principal, a player with no body in the table world, and a computer plays any seat left empty. A station in the gallery
becomes a client of a table world: its chairs fill the table's seats instead of holding the game's rows itself, and its
holodeck and glass draw the table's cells as they draw their own today. A browser or phone player joins the same table
through admission. This retires the stations' own game rows for every game that moves, in the same change.

The authority for a table runs wherever its players need it. A solo game runs in the browser tab with no server. A game
with others runs on a hosted authority or a player's World. A table carried from one authority to another, a solo game
on a phone that moves to a hosted authority when a friend sits down, is the cross-world flagship at small scale and is
designed in step 1 even if it is built later.

### Who may sit, play and watch is authored

Whether a table can be watched, who may join it, whether computers fill empty seats and whether hands are open are rules
of play, authored per player, group and table. The engine's neutral default is the private table: only seated players
read it, nobody watches, and a seat is filled only through admission. The standard sets the values a casual table uses,
and a group or a table's host overrides them. When the layers disagree about being watched, the proposal is that the
most restrictive one wins, so a player can always keep their own game from being shown. That combining rule is itself
authored, with this as its default.

### A game's phone presentation

Each game gets a phone presentation beside its station presentation, authored in `.puck` in the standard and designed
as if the phone were the player's only view. Its contract is [the tabletop decision](../decisions/play.md#tabletop)'s,
and how a browser draws and activates it is [the UI decision](../decisions/ui.md#drawing-screens-and-mods)'s.

### The UI tree's table slice (step 2a)

The slice is the first part of [the UI decisions](../decisions/ui.md)' one tree, sized to a card table's phone
presentation and built where the desktop later shares it.

- **Where.** The authored tree is a world document section, `interface` (`WorldInterface` in `Puck.World.Schema`): a
  list of surfaces, each a root node. Its runtime is a new engine-services project, `Puck.World.Interface`: it instances
  a surface for one admitted seat, reads the rows its nodes bind as that seat may read them, lays the tree out for a
  viewport, and activates a node as that seat. The browser engine and the desktop both reference it;
  `Puck.World.Browser` only marshals it.
- **The seat.** A surface's reader and actor are the host's seat session, never a principal a call supplies: the table
  host opens a table for one seat, and its reads and writes are that seat's. The runtime reads rows only through the
  disclosure door (`WorldStateDisclosure.Compose`), in one type nothing else constructs, so a node cannot bind a cell its
  reader may not read. A back the reader is shown takes its place in its pile as its identity, never a card's key.
- **Activation.** A tap, a key, a native control and a headless verb all name a node to the runtime, which checks the
  node still stands, is enabled and is the seat's, fills its write from the reader's view, and submits it through the
  authority's door as the seat; the authority records the accepted write at its tick. No host submits a button's write
  itself.
- **Nodes.** `column`, `row` and `stack` lay children out; `collection` repeats its one child over the cells of a row as
  the reader reads them (or only its last few, a pile's top), binding `$key`, `$value`, `$index`, `$count` and `$hidden`
  (a back the reader may not read); `text` draws a template; `image` draws the creation its template names; `box`
  fills, rounds and outlines, the station's paints in the tree's terms; `button` holds a child tree and the cell write
  it dispatches, row, key and value each a template. Every template reads one way (`WorldInterfaceTemplate`): a cell
  `{state.<row>.<key>}`, a count `{count.<row>}`, a binding `{$…}`, or a word of one of the surface's named lists
  `{<list>[$key]}`, which is how a card's face and its spoken name both follow from its key. A node shows while its
  `when` holds, in the placements' `state(...)` condition vocabulary.
- **Layout.** Logical units scaled per surface, each child sized `fixed`, `fit` or `fill` (with a weight), with padding,
  gap (negative to overlap a fanned hand), alignment (`spread` fans a run to the room it has, overlapping only once it
  must) and clipping; text measured with `Puck.Text` in the standard's font.
- **Output.** A laid-out frame for the host: each visible node's id, rectangle, clip and paint commands (a box, a run
  of glyphs each placed by `Puck.Text`, an image), its role, label, enabled state and focus order, and the buttons' hit
  regions. The host draws the paint, projects the semantics by the same ids, and sends activations back.
- **Neutral defaults.** A node with no style draws only its children, text takes the engine's neutral theme, and a world
  with no `interface` section has none.
- **Not in the slice.** Expressions beyond templates and conditions, scrolling, text fields and pad focus navigation:
  the UI plan's steps 3 and 4 add them.
- **The invariant.** A surface reads only what its reader's disclosure admits, through the one door the runtime reads
  rows by, and changes the table only by a write the authority judges.

### Creation images (step 2c)

The CPU path from a creation to an image exists in the CLI: `RestScene.Compose` stands the bodies and placements that
show a set of prototypes, `MeshCpuBake.Bake` bakes their groups on the CPU, and `MeshRaster` with
`MeshPreviewImage.Render` draws views that `PngEncoder` writes (`src/Puck.Cli.Worlds/Mesh/`). Two facts shape the step.
The rest scene stands only a prototype some look, body or placement shows, so a table world declares the deck's faces
and their looks (`cardDeckPrototypes` and the station deck's looks) for its images to have geometry; and the preview's
image is diagnostic (a caption strip, one camera-fixed light, an opaque background).

- **The product.** An image of a creation from an authored view (face-on for a card, a fixed three-quarter view for a
  chess piece) under authored lighting whose neutral default is palette albedo with one key light, on a transparent
  background, at the resolution the surface draws it at, keyed by the creation's identity, its palette, the view, the
  resolution and the deriving code (`DerivedBytes`, `CodeIdentity`).
- **Who derives it.** The official build derives every image a composed world's interface names and publishes it as an
  asset; the browser engine derives one again on a miss, which moves the rest scene, the CPU bake and the rasteriser
  out of the CLI into an engine-services home both reach. The published copy holds no authority over the result.
- **What the page does.** It decodes each image once into a bitmap the canvas draws, and draws the stand-in only while
  an image is on its way.

### One client for the web and the phone

The website's game pages and the companion app are the same client. It runs the table's rules in the same engine
compiled to WebAssembly, draws the game's phone presentation, and connects to a hosted table through `Puck.Networking`.
The authority speaks QUIC alone (`WorldPeerHost`), and browsers cannot open raw QUIC connections, so the client needs a
browser transport behind `Puck.Networking`'s abstraction. On Android the client starts as the website installed as an
app and becomes a store package of the same code, with notifications, haptics and background sync added where the web
lacks them.

### Stations watch live tables

A directory lists the tables that may be watched. A station nobody is using follows one and draws it as its idle play,
reading the table's public rows only, so every hand shows as backs. The directory lives in the coordination world
[the groups decisions](../decisions/play.md#groups) design. A station watching a table is distinct from a portal mirror,
which shows its own world.

### The companion app's pages

The app shows the player's menu pages (companions, quests, marks, notes, [the hub plan](hub-and-saves.md)) from the same
data, the player's identity document, rather than a second interface. Zelda Notes suggests the shape: the game publishes
a player's play and the app reads it, and the app grants what a world then redeems.

| Zelda Notes | Puck counterpart |
|---|---|
| Voice-guided navigation to places | The companion's guidance to marks and quest objectives |
| Voice memories at places | The companion's introductions of new places |
| Play data, medals, global play data | The player's record, and totals across the MMO |
| Today's record with screenshots | The notes page, with frame captures |
| A daily bonus redeemed in the game | A grant made in the app, redeemed in a world that may restrict it |
| Sharing builds | Sharing creations |

## Steps

| Step | Delivers | Check |
|---|---|---|
| 1. A card table is a world | Seats filled by principals with no body, the authored table policy with its private default, and the design for carrying a table between authorities, over the table world that stands today (seat 1 fixed as `seat1`) | `puck_world_start` boots the table world; two admitted players and two computers play a hand, each player reading only their own hand (`world.state crazyEightsHand1Of0` read as each recipient); `puck test --reproduce` |
| 2a. The UI tree's table slice | The tree's first slice in shared C#: a per-seat root with safe area and scale, row, column and stack layout with clips, a keyed collection over a row the player reads, state-bound text and images, buttons dispatching cell writes with release cancellation, hit-testing, roles and labels; authored in `.puck`; laid out headless and exported to the browser | A tree authored in a test world lays out and answers taps headless (`world.ui`), the same in the desktop engine and in the browser engine |
| 2b. The web host | The portal's `/play/<table>` page, on World Studio's worker-backed `WorldEngine` facade extended with batched tree output and activations: Canvas 2D drawing of the laid-out tree at the device's pixel ratio, each glyph where `Puck.Text` placed it, the same nodes projected into native HTML controls by id | A tree from 2a drawn and played by touch, by keyboard and through a screen reader (TalkBack) in Chrome on a Pixel, focus moving in step on canvas and in HTML and each activation applied once |
| 2c. Creation images | The shared bake and rasteriser behind `puck mesh preview` given a product of their own: an authored view and lighting with a neutral default, no diagnostic captions, cached as a derived product (`DerivedBytes`, `CodeIdentity`) keyed by creation, palette, view, resolution and deriving code, published by the official build under its validation and derived by the browser engine on a miss, counted | The deck's 52 faces and back published as images by a local official build; a cleared cache derives one face in the browser; the two agree (whether to the byte is unverified for the float path, and the check reports which) |
| 2d. Crazy Eights on a phone | Crazy Eights' phone presentation module beside its station module: the hand in thumb reach, the stock and discard above it, the other seats' counts and scores, a suit picker when the rules ask, legal cards from `crazyEightsMayPlay` through the rules; the table's tape (its instance identity, its private draw inputs and each accepted write at its tick) | Chrome on a Pixel plays a hand on the website against three computers, their hands hidden; its tape replayed in `Puck.World` reaches the same state hash; two readers and a seat change each see only their own view. On the Pixel, warm and cold, solo and hosted: the cold time to a playable hand, touch-to-feedback apart from the authority's acknowledgement, and the cost of deriving a missing image |
| 3. Network play from the browser | The browser transport; guest principals minted on a first visit and linkable to an account later | Two phone browsers and a `Puck.World` client play at one hosted table, each reading only its own hand |
| 4. Stations sit at table worlds | The station's chairs fill a table world's seats, and the station's own Crazy Eights rows retire; its glass and holodeck draw the table's cells as they draw their own today, so an engine player's game keeps its look and feel | An engine player at gallery station a1 and a phone player play one hand together, each seeing the other's play within a tick of the authority applying it; the station holds the engine's frame bars and the phone the Pixel line's numbers while they play |
| 4b. A game moves between the clients | Both directions of the seamless move: a player's game at a table carries from the browser tab's authority to a station's (a hand begun on the phone continues at a gallery station) and back (a station's game continues on the phone). A table only its own player sits at carries whole, its tape and state with it, since no one else's secrets are in it; a table with other people carries only its authored public rows at a hand boundary, with fresh draws on the authority that receives it ([the research](web-and-phone/research-transport-and-identity.md#carrying-a-tables-authority)) | A solo hand begun in Chrome on a Pixel continues at station a1 at the same state hash, and a hand begun at a1 continues on the Pixel the same way; a shared table moves at its next hand with no hidden card disclosed to anyone it was not dealt to |
| 5. Stations watch live tables | The directory of watchable tables; an idle station following one | A game played on a phone shows at an idle gallery station with its hands as backs, and leaves it when its table turns private |
| 6. The companion app | The installable app, then the menu pages, then the companion's guidance, grants redeemed in a world and shared creations | Each feature used from the phone against a running world |
| 7. Every game | Klondike, FreeCell, Sudoku, tic-tac-toe, checkers and chess as table worlds with phone presentations | Each played from a phone, and with an engine player where the game seats two or more |

Step 1 depends on the bodiless seat the finder foundation names ([play](play.md#dormant-packages-after-fundamentals)).
Step 2a builds the first slice of the UI plan's tree ([the UI plan](ui.md), steps 3 and 4), which the desktop then
draws with its own renderer; 2b to 2d build on it. The presentation research is
[the code reading](web-and-phone/research-presentation-code.md),
[the second family's](web-and-phone/research-presentation-codex.md) and its review's findings, routed into the steps
above. Step 6 opens with a research round on Android
packaging and shipped companion apps, which no round has covered. Step 3 builds the guest identity, which no plan
designs yet: a guest key minted in the browser and vouched for by a guest sign-in provider
([the transport and identity research](web-and-phone/research-transport-and-identity.md#identity)). Step 5 depends on
watching without a body, which
[replication](replication.md)'s interest step designs as an unembodied spectator, and on the coordination world.

## Open decisions

- **The phone's numbers (the owner's).** The device is settled: the Pixel line
  ([decision](../decisions/play.md#tabletop)). What counts as passing there is not: the proposal is the frame rate the
  phone's display runs at with no dropped frame while a hand is played, and touch-to-feedback within 100 ms, measured
  apart from the authority's acknowledgement.
- **Physical tokens on a phone.** The gallery's chess is judged from where rigid pieces settle. Whether the phone's
  chess moves by touch through the move door alone, or shows the same settling bodies, is the phone presentation's
  call, made in step 7.

---

[Plans](README.md) · [The tabletop decisions](../decisions/play.md#tabletop)
