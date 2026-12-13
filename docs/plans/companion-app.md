# The Puck companion app

A native Android app that runs the engine directly. Its first feature: a player sits in on a game at an in-world game
station from their phone, beside players at the station itself. Board games come first. Each item below has a pass/fail
check. An item's number is its name: a landed item's section goes, and the rest keep theirs. Delete this file when
the last item lands. A threshold marked *(proposed)* is an agent's estimate the owner has not confirmed: an agent working its item asks the owner to confirm or change it before treating it as the bar.

## Settled

- **A table is a world (B).** A station's game runs as a table world of its own. The station is a client of it: its
  chairs fill the table's seats, and its glass and holodeck draw the table's rows. The phone joins the same table world
  directly. The phone never joins the world the station stands in.
- **Rules are written once.** A game's `rules.puck` is the only statement of its rules. The station and the phone are
  two presentations of the same rows, and both submit moves through the same move door (`board-door.puck`). No client
  carries its own copy of a rule.
- **The app is native Android and runs the engine.** It uses the same client stack as the desktop (`Puck.World.Client`,
  `Puck.World.Interface`) on .NET for Android, with the Pixel line as the target device.
- **Two authority models, one phone flow.** In the MMO, the official world runs in Azure (`Puck.World.Silo`) and hosts
  its stations' table worlds. In single-player, the player's own dedicated world hosts them, on their PC or as a
  dedicated Azure instance. The phone does the same thing in both: find a table, get admitted, take a seat, play.
- **Pairing is a code at the station.** The station shows a QR code. Scanning it admits the phone to a seat as a guest
  principal, and an account can be linked later.
- **The board games are the port.** The card games follow later.

## What exists

- Rules, move door and station are separate modules for every board game (`worlds/standard/games/*/rules.puck`,
  `board-door.puck`, `board-station.puck`). The station's chairs, its CPU players and console commands all submit
  through the door.
- Crazy Eights stands as a table world (`worlds/standard/games/table-world.puck`, published as
  `worlds/official/tables/crazy-eights.puck`) and has a phone surface (`cards/crazy-eights-phone.puck`). That surface
  is the `interface` section, laid out for one reader by `Puck.World.Interface`'s `InterfaceSurface` over the rows
  `WorldStateDisclosure` gives that reader.
- Card tables key each hidden hand by a principal (`cardTableGrants`). Board games seat through station chairs and have
  no per-principal grants.
- Admission admits principals with no body (`sessionAdmissionRow`, `SessionRequest.Join`). A row can follow another
  world's disclosed row at a tick boundary (`WorldStateFollow`).
- Networking runs over QUIC alone (`QuicPeerTransport` behind `WorldPeerHost`). Whether `System.Net.Quic` works on
  Android is unverified.
- The website plays a solo Crazy Eights table in the tab (`Puck.World.Browser`'s `BrowserTable`, the portal's
  `/play/<table>`). It has no network play.

## Stream 0: gates

These two items decide whether the native path stands as designed. Do them first.

### 1. QUIC from a Pixel
- **Delivers:** A minimal .NET for Android app that opens a `QuicPeerTransport` connection to a `WorldPeerHost` and
  completes the handshake (`docs/reference/networking.md`, the handshake).
- **Done when:** The handshake completes from a Pixel to a World on the same Wi-Fi and to one in Azure. If
  `QuicConnection.IsSupported` is false on Android, the item instead ships msquic built for Android arm64 and loaded by
  the app. If that cannot work, it adds a second transport behind the peer seam. Which path is chosen, and why, is
  recorded in `docs/reference/networking.md`.
- **Touches:** `Puck.Networking`, a new Android test app.
- **After:** none.

### 2. The engine draws on a Pixel
- **Delivers:** The client stack builds for .NET for Android, and an Android window backend for `Puck.Platform` that
  the Vulkan backend presents into. Together they draw one `InterfaceSurface`.
- **Done when:** On a Pixel, Crazy Eights' phone surface draws from a table world whose authority runs on the device.
  Taps play a hand, with no dropped frame at the display's rate during play.
- **Touches:** `Puck.Platform`, the Vulkan backend, `Puck.World.Interface`, `Puck.World.Client`.
- **After:** none.

## Stream 1: board games as table worlds

### 3. One table-world template for every game
- **Delivers:** `table-world.puck` becomes game-agnostic: `tableWorld(game, players, computers, surfaceSeat)`. The game
  supplies its parts as templates: state for one table, rules, computer, grants for named principals, and a phone
  surface. Crazy Eights and Reversi are the first two games to supply them. `worlds/official/tables/` publishes both.
- **Done when:** Both table worlds boot. A `puck test` world plays each with two admitted principals and computers in
  the other seats, and each principal reads only what disclosure allows it. All existing game test worlds pass
  unchanged.
- **Touches:** `games/table-world.puck`, `cards/crazy-eights*.puck`, `reversi/rules.puck`, `worlds/official/tables/`.
- **After:** none.

### 4. Board-game seats held by principals
- **Delivers:** A board game's seat is held by a principal, written into the seat's row as the card games do, with
  grants that let that principal submit through the door for its own seat only. Station chairs and admitted principals
  seat players the same way. The shared parts live in `board-station.puck` and `board-door.puck`, and every board game
  uses them.
- **Done when:** In the Reversi table world, two admitted principals each move only their own pieces. A move submitted
  for the other seat is refused by the door, and the CPU fills an empty seat. Every board game's test worlds pass.
- **Touches:** `board-door.puck`, `board-station.puck`, each game's `rules.puck` grants.
- **After:** 3.

### 5. A station is a client of a table world
- **Delivers:** A station's chairs fill a table world's seats, submitting to its door across worlds. Its glass and
  holodeck draw the table's rows, followed with `WorldStateFollow`, and the station's own rows for that game retire.
  Table worlds are hosted beside their station's world: in the silo for the official world, and in the same
  `Puck.World` process for a dedicated world.
- **Done when:** Reversi's station test worlds pass against a table world. An engine player at a gallery station sees
  every move within one tick of the table's authority applying it. The station holds the engine's frame bars.
- **Touches:** `board-station.puck`, `game-station-set.puck`, `WorldStateFollow`, the cross-world submission path,
  `Puck.World.Silo`.
- **After:** 4.

## Stream 2: pairing and identity

### 6. A join code at the station
- **Delivers:** A station shows a QR code naming its authority's endpoint, the table world, and a one-time admission
  token for a free seat. Admission seats the token's holder as a principal there.
- **Done when:** Laws hold three cases. A principal presenting the token takes the seat. A reused or expired token is
  refused. A seat taken at the station first leaves the token unusable.
- **Touches:** admission (`sessionAdmissionRow`), `board-station.puck`, the station's glass.
- **After:** 5.

### 7. The phone's identity
- **Delivers:** The app mints a guest key on first launch and keeps it in the Android keystore. The handshake proves the
  phone is that principal, under the identity rule `networked-play.md` settles (per-member identity proof). Linking an account
  later keeps the principal.
- **Done when:** A phone rejoins its seat after the app restarts, as the same principal. A second phone presenting the
  first one's token is refused.
- **Touches:** the handshake, `Puck.Attestation`, the app.
- **After:** 1.

## Stream 3: the phone client

### 8. Reversi's phone surface
- **Delivers:** `reversi/phone.puck`: an `interface` surface over the same rules' rows. It shows the board, legal moves
  from the rules, the score, the turn and the CPU level, and its taps submit through the door.
- **Done when:** A test world drives the surface headless (taps become moves) and plays a full game to its result, with
  every move judged by `rules.puck`.
- **Touches:** `worlds/standard/games/reversi/`.
- **After:** 3.

### 9. The companion app, first feature
- **Delivers:** The Android app's first feature end to end: scan a station's code, connect, join the table world, take
  the seat, and draw the game's phone surface, with haptics on move and turn.
- **Done when:** On the same Wi-Fi as a PC running the gallery, a Pixel scans station a1's code and plays a full game of
  Reversi against an engine player at a1. Each sees the other's moves within one tick of the authority applying them.
  The phone shows no dropped frame at the display's rate *(proposed)*, and touch-to-feedback is within 100 ms
  *(proposed)*, measured apart from the authority's acknowledgement.
- **Touches:** the app, `Puck.World.Client`.
- **After:** 2, 5, 6, 7, 8.

## Stream 4: the two authority models

### 10. The MMO: the official world in Azure
- **Delivers:** Item 9's flow against the official world hosted in Azure, where the station's table worlds run in the
  silo.
- **Done when:** A Pixel on cellular joins a station's table in the Azure-hosted official world and plays a full game
  with an engine player connected to the same world.
- **Touches:** `Puck.World.Silo`, `src/Puck.Azure.Resources` (the endpoint the code names).
- **After:** 9.

### 11. A dedicated single-player world
- **Delivers:** The app remembers the authorities a player has paired with, which are their own dedicated worlds, and
  lists those worlds' open tables. Scanning is needed only the first time.
- **Done when:** A Pixel pairs once with a player's world on a PC and later rejoins a table there without scanning. The
  same works against a dedicated Azure instance keyed to that player.
- **Touches:** the app, admission, `Puck.World.Silo` (a world keyed by its owner).
- **After:** 9.

## Stream 5: the other board games

### 12. Every board game from the phone
- **Delivers:** Checkers, tic-tac-toe, chess, Go, backgammon and the rest supply item 3's parts and a phone surface.
  Their stations become table-world clients as Reversi's did.
- **Done when:** Each is played on a Pixel against an engine player at a station. Each game's test worlds pass.
- **Touches:** `worlds/standard/games/*`.
- **After:** 9.

## Later, beyond the first feature

These keep their place but none of them is the first feature's. Each becomes an item when the owner picks it.
- Card games' stations as table-world clients (Crazy Eights first, since its table world exists).
- A game moving between phone and station mid-game (the hand continues at the same state hash).
- Network play from the website: a browser transport, since browsers cannot open raw QUIC.
- Idle stations showing live public tables, from a directory of watchable tables.
- The companion's pages: the player's record, notes, guidance to marks, and grants redeemed in a world, after
  Zelda Notes' shape.

---

[Engine manual](../README.md)
