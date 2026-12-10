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
- **One client serves the web and the phone.** The engine in WebAssembly runs a table's authority and lays its
  presentation's UI tree out, and the page draws it with Canvas 2D and native HTML controls
  ([decision](../decisions/ui.md#drawing-screens-and-mods)).
- **Crazy Eights is the first game.** Its hidden hands, four seats and computer players test bodiless seats, the
  disclosure per player and mixed clients at once. Klondike and the other games follow.
- **One decision is the owner's:** which phone sets the bar for frame time and latency ([Open decisions](#open-decisions)).

## What exists

- **The rules are separate from how a game is drawn.** Each game's rules (`worlds/standard/games/*/rules.puck` and the
  card games under `worlds/standard/games/cards/`) play as cells, and its `station.puck` is one presentation of them.
- **A table world's authority runs in a browser tab.** `Puck.World.Browser`'s table host (`BrowserTable`, the `Table*`
  exports) runs the server's own `WorldServer` over a table world, read as one player through disclosure and written
  through the server's submission door, and the portal plays it (`portal/src/tables/tableSession.ts`). The official
  build publishes the website's table (`worlds/official/tables/crazy-eights.puck`) beside the official world.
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

Each game gets a phone presentation beside its station presentation, authored in `.puck` in the standard: a UI tree
laid out portrait-first, designed as if the phone were the player's only view, bound to the table's rows as that player
reads them and dispatching the seat's inbox writes. It wears the station's look by reference, and a card face or a
chess piece reaches it as an image derived from its creation, a cache the official build publishes and the browser
derives again on a miss ([decision](../decisions/play.md#tabletop)).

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
| 2b. The web host | The portal's `/play/<table>` page: Canvas 2D drawing of the laid-out tree at the device's pixel ratio in the standard's font, the nodes' roles, labels and focus projected into native HTML controls, input forwarded to the tree | A tree from 2a drawn and played by touch and by keyboard on a phone browser; a screen reader names each control |
| 2c. Creation images | The CPU bake and rasteriser behind `puck mesh preview` moved to a shared home and cleaned of their diagnostic captions and lighting; images keyed by creation, palette, view, resolution and deriving code, published by the official build and derived by the browser engine on a miss, counted | The deck's 52 faces and back published as images by a local official build; a cleared cache derives one face in the browser; the two agree byte for byte |
| 2d. Crazy Eights on a phone | Crazy Eights' phone presentation module beside its station module: the hand in thumb reach, the stock and discard above it, the other seats' counts and scores, a suit picker when the rules ask, legal cards from `crazyEightsMayPlay` | A phone browser on the website plays a hand against three computers, their hands hidden; the same input replayed in `Puck.World` reaches the same state hash |
| 3. Network play from the browser | The browser transport; guest principals minted on a first visit and linkable to an account later | Two phone browsers and a `Puck.World` client play at one hosted table, each reading only its own hand |
| 4. Stations sit at table worlds | The station's chairs fill a table world's seats, and the station's own Crazy Eights rows retire | An engine player at gallery station a1 and a phone player play one hand together |
| 5. Stations watch live tables | The directory of watchable tables; an idle station following one | A game played on a phone shows at an idle gallery station with its hands as backs, and leaves it when its table turns private |
| 6. The companion app | The installable app, then the menu pages, then the companion's guidance, grants redeemed in a world and shared creations | Each feature used from the phone against a running world |
| 7. Every game | Klondike, FreeCell, Sudoku, tic-tac-toe, checkers and chess as table worlds with phone presentations | Each played from a phone, and with an engine player where the game seats two or more |

Step 1 depends on the bodiless seat the finder foundation names ([play](play.md#dormant-packages-after-fundamentals)).
Step 2a builds the first slice of the UI plan's tree ([the UI plan](ui.md), steps 3 and 4), which the desktop then
draws with its own renderer; 2b to 2d build on it, and the two presentation research records are
[the code reading](web-and-phone/research-presentation-code.md) and
[the second family's](web-and-phone/research-presentation-codex.md). Step 6 opens with a research round on Android
packaging and shipped companion apps, which no round has covered. Step 3 builds the guest identity, which no plan
designs yet: a guest key minted in the browser and vouched for by a guest sign-in provider
([the transport and identity research](web-and-phone/research-transport-and-identity.md#identity)). Step 5 depends on
watching without a body, which
[replication](replication.md)'s interest step designs as an unembodied spectator, and on the coordination world.

## Open decisions

- **The phone's bar (the owner's).** The bars name no phone. Which phone, at what size, sets the frame-time and
  input-latency bar for the web and phone client?
- **Physical tokens on a phone.** The gallery's chess is judged from where rigid pieces settle. Whether the phone's
  chess moves by touch through the move door alone, or shows the same settling bodies, is the phone presentation's
  call, made in step 7.

---

[Plans](README.md) · [The tabletop decisions](../decisions/play.md#tabletop)
