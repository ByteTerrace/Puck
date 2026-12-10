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
- **One client serves the web and the phone,** and a research round decides how it draws and connects before anything
  is built (step 0).
- **Crazy Eights is the first game.** Its hidden hands, four seats and computer players test bodiless seats, the
  disclosure per player and mixed clients at once. Klondike and the other games follow.
- **One decision is the owner's:** which phone sets the bar for frame time and latency ([Open decisions](#open-decisions)).

## What exists

- **The rules are separate from how a game is drawn.** Each game's rules (`worlds/standard/games/*/rules.puck` and the
  card games under `worlds/standard/games/cards/`) play as cells, and its `station.puck` is one presentation of them.
- **The engine already runs in a browser.** `Puck.World.Browser` publishes `Puck.World.Schema`, `Puck.State`,
  `Puck.State.Rules` and the `.puck` toolchain to WebAssembly, and World Studio runs its rule tick there. It does not
  reference `Puck.World.Server`, so a whole world's tick (admission, seats, the population) has not run in a browser.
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

Each game gets a phone presentation beside its station presentation, authored in `.puck` in the standard: the layout,
the controls and the camera a phone player has, designed as if the phone were their only view. It reads the same cells
the station reads and wears the same look: the station's palette, the deck's faces and the chess set. A chess piece or
a card that is an SDF creation reaches the phone as whatever the draw path decides (step 0), derived from the creation
as a cache, never authored twice.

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
| 0. Research round | Across model families, before building: how the browser draws (a WebGPU backend of Puck's renderer, or a browser drawer of the UI tree and baked meshes); the browser transport (WebTransport or WebSocket under `Puck.Networking`); what of `Puck.World.Server` a table's authority needs in WebAssembly; Android packaging; and the patterns of shipped companion apps | A decision for each, written into the decision record, and this plan revised from it |
| 1. A card table is a world | Crazy Eights as a table world from the standard's modules: seats filled by principals with no body, computers at empty seats, the authored table policy with its private default, and the design for carrying a table between authorities | `puck_world_start` boots the table world; two admitted players and two computers play a hand, each player reading only their own hand (`world.state crazyEightsHand1Of0` read as each recipient); `puck test --reproduce` |
| 2. Solo in a browser | The table world's authority running in the browser tab; Crazy Eights' phone presentation authored in `.puck` | A phone browser on the website plays a hand against three computers, their hands hidden; the same input replayed in `Puck.World` reaches the same state hash |
| 3. Network play from the browser | The browser transport; guest principals minted on a first visit and linkable to an account later | Two phone browsers and a `Puck.World` client play at one hosted table, each reading only its own hand |
| 4. Stations sit at table worlds | The station's chairs fill a table world's seats, and the station's own Crazy Eights rows retire | An engine player at gallery station a1 and a phone player play one hand together |
| 5. Stations watch live tables | The directory of watchable tables; an idle station following one | A game played on a phone shows at an idle gallery station with its hands as backs, and leaves it when its table turns private |
| 6. The companion app | The installable app, then the menu pages, then the companion's guidance, grants redeemed in a world and shared creations | Each feature used from the phone against a running world |
| 7. Every game | Klondike, FreeCell, Sudoku, tic-tac-toe, checkers and chess as table worlds with phone presentations | Each played from a phone, and with an engine player where the game seats two or more |

Step 1 depends on the bodiless seat the finder foundation names ([play](play.md#dormant-packages-after-fundamentals)).
Step 2 depends on the UI tree ([the UI plan](ui.md), steps 3 and 4). Step 3 builds the guest identity, which no plan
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
