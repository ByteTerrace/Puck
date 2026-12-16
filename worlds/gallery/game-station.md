# Debug world game station

The debug world set's game station is the standard's
([`../standard/game-station.puck`](../standard/game-station.puck)): a table in
the display stations' family whose top is one glass display that swaps games
through its chooser, as a display station's turntable swaps shapes. Its table has
a cream cap bevelled at the rim, the console glass set in it, a glowing line
under the cap's lip, an ochre apron with a teal seam, a brass rail along each
edge, and a cream column on a teal foot. The glass stands 0.95 m over the floor
and is 2 m square, room for a player at each of its four edges. A station placed
with a `yaw` turns as one: its table and glass, its chooser, consoles and
hologram, its chairs, its pick grid and boards (which turn with the placement
that anchors them), and the pieces and cards its games stand on it.

## The owner's rulings

- **Every station is a game table with its own games.** A station swaps games
  through its chooser (chess, Klondike, FreeCell, Sudoku, Crazy Eights,
  tic-tac-toe, checkers) and keeps its own state for each game it can show, so swapping
  games or playing at one station never touches another. The gallery is planned
  to hold twelve, as it holds twelve display stations.
- **Choosing a game is a holotable, simple and intuitive above all.** The game
  being browsed turns as a hologram above the table, and each seated player has
  three large buttons: ‹, PLAY and ›.
- **Four players may stand at a table, and each has their own section of the
  interface:** a console along their edge, clean and digital in the hologram's
  and the display stations' futuristic family rather than a text overlay. The
  controls appear only where someone sits: a player alone sees them on their own
  side and nowhere else.
- **The prompt faces the player.** SELECT A GAME hangs over the hologram on a
  plate that leans to face the seated player square on, since a plate standing
  upright looks tilted from the chair.
- **Each game's description reads like a game description in the wild**, a
  sentence or two a player would recognise from a box or a store page.
- **Open hands are for learning; hidden hands are the competitive game.** Seeing
  the computer's hands helps someone learning Crazy Eights, so the table keeps
  that as a choice, and the competitive game deals every hand but your own face
  down.
- **Touch is first class at the game tables**, as at the display stations: a
  finger plays every game and works every button, the same way a mouse does.
- **The board is a holodeck.** When a game that uses tokens is shown, the board
  materializes that game's tokens as real bodies (the standard chess set's
  pieces, the deck's cards, checkers' men) and releases them when the game changes or ends.
  Players pick pieces up, set them down and knock them over, and the game is
  judged from where they settle. The station is where the worlds play chess;
  the old physical chess table is retired, and the single-purpose game displays
  retire as the owner migrates them.
- **Two seats for chess.** A player in the far chair plays the other side; with
  no one there the computer plays it. Anyone else watches. Klondike and FreeCell stay one
  player's.
- **Crazy Eights is played on the standard holo table, as chess is.** Its hidden
  hands lie flat on the glass, each read by whoever holds the seat's chair: a
  chair's holder is written into the seat's audience row, so a player at another
  machine is dealt backs for every hand but their own.
- **NEW GAME works for every game**, chess included.
- **Sudoku is 9x9, on every station, its lab and the standard.** A digit that
  clashes with its row, column or box is written and marked in the clash colour
  on every cell it clashes with (a world may refuse it instead,
  `sudokuGame(refusesClashes: true)`), and the puzzle is solved when the grid is
  full with no clash. Pencil marks are part of the game.
- **Every operation is bounded in memory and CPU**, and twelve stations at once
  stay cheap: an idle station does no rule work, a station's rules wake only on
  its own input or its game's state, the computer's search runs bounded and
  only for the station whose turn it is, and shared data (piece and card
  meshes, the catalog, the status lines) exists once.
- **The layout is centred on the glass**, sized to read from the chair, and the
  buttons and status line read clearly. The washed-out glass and streaked
  reflections in gallery daylight are a renderer defect owned elsewhere; the
  station's own contrast and sizing are its own.

## How a station is built

[`game-stations.puck`](game-stations.puck) is the set's library: the catalog,
a list of the games' records, and the room that stands stations on their own.
Each game's station module hands over one record
([`../standard/game-station-set.puck`](../standard/game-station-set.puck)'s
`gameStationGameOf`): its title, description and emblem, the bodies it stands
at a station, the kits it shares (the card deck, the solitaires' outlines), its
board paints, and the templates of what the world holds for it, its rules of
play and its play at the glass. `gameStationSet` expands them once over the
world's list of stations (the standard's `gameStationSetOf`), each kit once
however many games list it, and `gameStationRoomBodies` sizes the population
from the records' bodies.

**Adding a game** is writing its station module with its record and listing the
record in the catalog: the set, the room and every world that stands stations
take it from there. Its rules sweep the stations as the others' do
(`forEach: gameStationOf`, or a family a member a station), its constant lookup
tables are `ruleOwned` so a read of one wakes no other station
([analysis](../../docs/reference/state/analysis.md#price-by-change)), and its
computer player's gates open with the station's own conditions (whose turn,
whether the computer plays it) so the station's guard spares its scoring while
it waits.

Every station plays one set of rules: each rule sweeps the stations, and a
station is its place `i` in the list (`$member` in a rule, `0` for the first in
the console), so a change at one station wakes and costs that station's bindings
alone ([analysis](../../docs/reference/state/analysis.md)), and twelve stations
cost at most twelve times one station's costliest change ([Cost](#cost)).

- **Each station's own things** are one definition every station stands:
  the table is an instanced placement standing at each station's frame, and
  every other row of a station is written once against the standard's
  `gameStationTemplate`, its id spelling the instance token, so station `i`'s
  rows are named `station<i>-...`: its table and pick grid (`station<i>-table`,
  `gameStationCells<i>`, over its own topology of that name), its chooser
  (`station<i>-chooser`, worn while it is choosing) and hologram
  (`station<i>-holo`, wearing the browsed game's emblem), its chess board's
  placement (`station<i>-chess-board`, anchoring the grid `chessBoard<i>`), its
  piece bodies (`station<i>-piece<n>`), its card bodies (`station<i>-card<k>`)
  and its piles' outlines. The station's creations are one prototype each
  (`gameStationTable`, `gameStationChooser`, each game's board such as
  `goStationBoard`), whose paints read the rows of the station wearing them.
- **Every station's state**, a cell under its place or its member of a family of
  rows: the rows its paints and the console read (`gameStationGame`, -1 while
  choosing, `gameStationBrowse`, `gameStationTitle`, `gameStationDescription`,
  `gameStationStatus`, `gameStationPickOf<i>`, the chess board's
  `chessStationShowOf<i>` and `chessStationRingCodeOf<i>`, each a code that
  numbers its paints' inks), its
  chairs (`gameStationChairOf<i>`, the presses beside it, and each chair's press
  in `gameStationPressOf<i>`), its chess game
  (`chessTurn<i>`, `chessBoard<i>`, `chessPieceCellOf<i>` and the rest of
  the standard's chess rules' `chessGameState`,
  [`../standard/games/chess/rules.puck`](../standard/games/chess/rules.puck)), its play at
  the glass ([`../standard/games/chess/station.puck`](../standard/games/chess/station.puck)'s
  `chessStationState`) and its Klondike and FreeCell tables.
- **The rules**, one set at the world's top level: the station's deck standing while
  a card game is shown (`cardStationRules`,
  [`card-station.puck`](../standard/games/cards/card-station.puck)), Klondike
  ([`klondike.puck`](../standard/games/cards/klondike.puck)), FreeCell
  ([`freecell.puck`](../standard/games/cards/freecell.puck)), Crazy Eights
  ([`crazy-eights.puck`](../standard/games/cards/crazy-eights.puck)) and Hearts
  ([`hearts.puck`](../standard/games/cards/hearts.puck)), each over the card tables
  ([`table.puck`](../standard/games/cards/table.puck)), which sweep the stations' tables
  (`forEach:` each game its own, `klondikeTable`, `freecellTable`, `crazyEightsTable` and `heartsTable`, each
  playing while the station shows that game) or a family whose member `i` is station `i`'s
  (`forEach: cardStationCardOf`); then the chairs, each station's touches (one
  sweep a station, `forEach: contacts(<id>-table)`) and the chooser
  (`gameStationRules`), chess's judge, computer and doors and the station's
  play, holodeck and glass, which sweep the stations (`forEach: gameStationOf`,
  one cell a station) or every station's pieces (`forEach: chessPieceCodeOf`,
  the piece bound to `$each` and the station to `$member`); and the rules
  that read the chairs (`klondikeStationRules` and `freecellStationRules`, the
  solitaire station's own ([`solitaire-station.puck`](../standard/games/cards/solitaire-station.puck)), Sudoku's,
  `crazyEightsStationRules`, `heartsStationRules`, `ticTacToeStationRules` and `checkersStationRules`, over tic-tac-toe's and
  checkers' own rules,
  [`../standard/games/tic-tac-toe/rules.puck`](../standard/games/tic-tac-toe/rules.puck) and
  [`../standard/games/checkers/rules.puck`](../standard/games/checkers/rules.puck)).
- **Each station's chess computer** is a search job of its own, `chessComputerSearch-<id>`, over
  its own game's rows: its judge evaluates every rule for its own station's
  bindings alone (the job's `member`), and a row only another station's bindings
  read is no input of the job, so a move at one station never restarts
  another's search.
- **The holodeck** ([`../standard/holodeck.puck`](../standard/holodeck.puck)) is
  the pool of bodies a game's tokens stand as: each body an inhabited placement
  admitted by its pool's cell (one write through `holodeckShow` when the
  station's game changes) and counted by its own (through `holodeckSet`, for a
  captured piece or a queened pawn's new look), posed once it exists. Chess's
  pieces live in rows of their own (`chessShown`, `chessSince`, `chessLive`,
  `chessAt`), the cards in the default ones (`holodeckShown` and the rest), and
  each station's pool of each is keyed by its place in the list. A materialized
  body takes the population's highest free slot, so a world sizes its bodies
  for the largest token game each station hosts (`gameStationRoomBodies`, from
  each record's `bodies` or its authored body count). The catalog includes
  Reversi's 64 discs and Mancala's 48 seeds at the default opening. Spider reserves
  second deck for its record's `limit` stations.

Worlds that stand stations:

- [`game-station-root.puck`](../debug/game-station-root.puck) stands one station
  (id `station`, place 0) on a small floor. Boot it with
  `--world worlds/debug/game-station-root.puck`: seat 1 starts at the near chair
  (spawn `hero`) and seat 2 at the far chair (spawn `rival`).
- The gallery's board game room on level 2 ([`gallery/games.puck`](building/games.puck))
  plans twelve stations, six along each gallery like the portals and the toybox,
  `a1` to `a6` on the south gallery and `b1` to `b6` on the north
  ([`gallery/layout.puck`](building/layout.puck)'s `galleryGameStations`). Every
  station faces the void: the north row stands at yaw 180, so each `b` station
  mirrors its south twin, its near chair (White's) on the wall side.
  The gallery booted alone (`gallery.puck`), the official world (`official.puck`)
  and the fresh debug world (`debug.puck`) stand all twelve, places 0 to 11
  in that order, each holding its own games and its cards as a holodeck pool
  (`galleryStandBodies` sums their bodies). The prior-art debug world stood only
  the first, `a1` ([`game-station-deck.puck`](../../experimental/debug-world/game-station-deck.puck)).
- The board games lab ([`labs/board-games.puck`](../debug/labs/board-games.puck)) stands
  one station, and its stress mode
  ([`labs/board-games-stress.puck`](../debug/labs/board-games-stress.puck)) twelve, each
  playing chess against itself (`autoplay`).
- The test worlds ([`chess-tests.puck`](../debug/chess-tests.puck),
  [`klondike-tests.puck`](../debug/klondike-tests.puck),
  [`freecell-tests.puck`](../debug/freecell-tests.puck),
  [`game-station-chooser-tests.puck`](../debug/game-station-chooser-tests.puck),
  [`tic-tac-toe-station-tests.puck`](../debug/tic-tac-toe-station-tests.puck),
  [`checkers-station-tests.puck`](../debug/checkers-station-tests.puck)) stand
  stations of their own on `gameStationRoom`, the root's small room, which boots
  them choosing unless a test world names a game to `start` on.

## The glass

A station boots choosing, its glass bare but for the projector:

- in the middle of the glass, a projector's ring with a pip around it for each
  game (the browsed game's amber), and rays rising from it to the hologram: the
  browsed game's emblem, turning slowly so each player sees it face on in turn.
  This is the chooser, a creation of its own a hair over the board area, worn
  while the station shows no game.

Each seated player's place shows a console of their own, a creation the place's
placement wears while its chair is held (`gameStationConsoleOf`): a dark panel
along the player's edge, framed in the place's colour (cyan near, amber left,
pink far, green right) with an L at each corner, read from their chair. While
choosing it holds ‹ at the player's left, PLAY and the browsed game's title on
a lit button in the middle, and › at their right; the browsed game's
description lies on the glass just inboard of it, over a line in the place's
colour, and a SELECT A GAME plate hangs over the hologram beyond it, leaning
back to face the player's eye square on. The four places' plates stand on a
square round the hologram, so two players' plates never meet.

Each game's station module hands over its emblem with its prototypes: chess a
rook, Klondike a cascade of cards, FreeCell four free cells over a card, Sudoku a
box of nine tiles, Crazy Eights a fan of cards carrying an 8, tic-tac-toe its
grid with X and O, and checkers a corner of the board with a man and a king on
it. A standing figure turns upright; a flat arrangement lies
nearly flat, so the seated players, who look down on it steeply, read its face.

While a game is shown, each seated player's console holds GAMES at their left,
NEW GAME at their right, and between them the game's title over its status line,
lettered in amber; the board area inside the consoles, 1.66 m square, is the
game's, and a game's line for a place (its score) lies just inboard of that
place's console, lit only while someone sits there. Every button and line is a
text paint, each line of capitals centred on its box by the text's `anchor`
(`capMiddle`), never by hand offsets.

- **Chess** draws 15 cm squares centred on the board area, and while chess is
  shown its pieces stand on them as rigid bodies at 1.5 times the standard
  set's size. The near chair plays White, the far chair Black. The near chair's cursor ring is pale cyan, the far chair's
  pink, a lifted piece's amber and the last legal move's two squares
  terracotta.
- **Klondike and FreeCell** lay their cards (16 by 23 cm) centred on the board
  area: the top row along the far side and the columns fanning toward the near
  chair.
- **Sudoku** draws its 9x9 board (11.5 cm cells, brass lines between the
  boxes, the boxes in a light and dark chequer) at the near player's left and a
  pad at their right: digits 1 to 9, ERASE and PENCIL, and EASY, MEDIUM and
  HARD. The board is a creation of its own a millimetre over the glass
  ([`../standard/games/sudoku/station.puck`](../standard/games/sudoku/station.puck)),
  which the station wears while it shows Sudoku. A given digit is cream, an
  entered one amber and a clashing one red. The near chair's cursor lights its
  cell teal and every cell holding the same digit a paler teal; the far chair's
  cursor is plum. Pencil marks stand in a three-by-three grid in their cell. The
  pad lights PENCIL while it is on, the level dealt next, and the digits the
  cursor's cell holds (its marks while PENCIL is on).
- **Crazy Eights** seats SOUTH at the near chair, WEST on its left, NORTH at the
  far chair and EAST on its right. Each hand lies flat in a fan along its seat's
  edge (12 by 17 cm cards, each a layer over the one before), tops away from the
  seat so the seat reads them upright, in suit and rank order from its left; a
  reader not holding the seat is dealt a back at each place. The card under a
  chair's cursor rises and slides toward its seat. The stock lies face down
  and the discard pile face up in the middle, the station's own card bodies, and
  each seated player's score line lies inboard of their console
  ([`../standard/games/cards/crazy-eights-station.puck`](../standard/games/cards/crazy-eights-station.puck)).
- **Tic-tac-toe** draws its board of three 30 cm cells a side centred on the
  board area, a creation of its own the station wears while it shows the game
  ([`../standard/games/tic-tac-toe/station.puck`](../standard/games/tic-tac-toe/station.puck)).
  The near chair plays X and the far chair O; a seated chair's cursor lights its
  cell, a won line lights amber, and each seated player's score line lies inboard
  of their console.
- **Checkers** draws 15 cm squares centred on the board area, a creation of its
  own the station wears while it shows the game, and while checkers is shown its
  men stand on the dark squares as bodies the rules pose
  ([`../standard/games/checkers/station.puck`](../standard/games/checkers/station.puck)):
  red at the near chair, white at the far. A king is two men stacked, its crown a
  second disc ringed in amber. The cursor ring (cyan near, pink far) follows
  the chair's steps across both light and dark squares. A selected man has an
  amber ring and the last move's two squares light up in terracotta. Each
  seated player's score line lies inboard of their console.
- **Hidden ranks** draws 15 cm squares centred on the board area, the lakes in
  water, a creation of its own the station wears while it shows the game, and its
  pieces stand on the squares as upright tiles the rules pose
  ([`../standard/games/hidden-ranks/station.puck`](../standard/games/hidden-ranks/station.puck)):
  red at the near chair, blue at the far. Each tile carries two faces riding its
  body: the one toward its owner shows its rank to its owner's seat and a blank plate
  to every other reader, since a player at another machine is never sent the other
  side's unrevealed ranks; the one toward the other side shows the rank once a strike
  has shown it. A side's selected piece (an amber ring) and the squares it can reach
  (green discs) are dealt from rows only that side's seat reads. A square's ring lights
  for each chair's cursor (cyan near, pink far) and the last move's two squares
  (terracotta). Each seated player's line holds SHUFFLE (at their left) and READY (at
  their right) while the armies are arranged, and the score once play begins. Two
  players at one machine share a screen that draws the operator's view, as the card
  games' hands do, so they see both armies' ranks until a local screen draws as its
  seats.
- **Dominoes** seats SOUTH at the near chair, WEST on its left, NORTH at the far
  chair and EAST on its right
  ([`../standard/games/dominoes/station.puck`](../standard/games/dominoes/station.puck)).
  Each hand stands upright on edge along its seat's edge with its pip faces
  turned toward its holder and shown as `domino-back` to every other reader; the
  tile under a chair's cursor rises, and once the hand is counted every
  remaining hand stands face up in a public shown rack. Played tiles materialize
  as rigid bodies laid flat along a serpentine line of play across the middle of
  the glass so matching pips meet end to end (players may stand them up and
  knock them over), while unplayed tiles stay unmaterialized and the boneyard
  lies face down in a corner clear of the racks.
- **Snake** draws its board on a creation the station wears while it shows Snake
  ([`../standard/games/snake/station.puck`](../standard/games/snake/station.puck)):
  a dark field framed by a solid rim (or muted border when wrapping is authored),
  painted directly from the grid in seat colours (cyan near, amber left, pink
  far, green right) with bright heads and amber food, and each seated player's
  score and best-score strip along their edge.

### Mancala and Reversi

**Mancala** starts with four seeds in each of six pits per row. The near
chair tends the near row and the far chair tends the far row. Pick a pit in
your row to sow its seeds counterclockwise, skipping the other store. A last
seed in your store earns another turn. A last seed in an empty pit on your
side takes that seed and the seeds opposite, provided the opposite pit holds
seeds. Once either row is empty, its opponent collects the remaining seeds
in their own store. The larger store wins. The seed bodies move one at a
time, and a move stands when the seeds settle in the planned cups. Authors
can change the opening seed count and capture variant with
[`mancalaGame`](../standard/games/mancala/station.puck).

**Reversi** starts with four discs in the centre. Black goes first from the
near chair and White plays from the far chair. Once the discs settle, green
rings mark legal squares for the seated player whose turn it is. The cursors
and last move have their own colours. Pick an empty square to drop a disc.
The table reads the settled disc's square and face. Every uninterrupted line
of opposing discs between the new disc and a friendly disc flips, in all eight
directions. A flipped disc cannot start another capture. An illegal drop returns
to the tray. The table announces a forced pass and gives the other player
another turn. When neither player can move, even with empty squares, the
larger disc count wins and equal counts draw. The final board stays up while
a player is seated. Returning to the game or sitting down again restores the
final position until someone starts a new game. [World Othello Federation rules](https://www.worldothello.org/about/about-othello/othello-rules/official-rules/english)

In both games the computer plays each empty chair. NEW GAME resets the
opening. For rules and physical arrangements, see the [Mancala rules
scenarios](../debug/mancala-tests.puck), [Mancala station
scenarios](../debug/mancala-station-tests.puck), [Reversi rules
scenarios](../debug/reversi-tests.puck) and [Reversi station
scenarios](../debug/reversi-station-tests.puck).

## Playing at a station

Walk up to a station and press the context button (E, or the pad's RB) within
2.5 m of its centre: the seat sits down in the free chair at the edge it faces
most squarely, one at each of the table's four edges, and the camera eases to the
glass from there. The same button stands
it up. A player joined to the station's world from another machine sits and
plays the same way: the station reads each chair through whoever holds it
(`chairPast`, `chairHeld` and `chairPointer` in
[contexts/tabletop.puck](../standard/contexts/tabletop.puck)).

| Device | Move the cursor | Lift, play or tap | Put back | Stand up |
|---|---|---|---|---|
| Touch or pen | Touch a square, a card or a button | Tap, or drag from one place to another | Tap what you lifted | E |
| Mouse | Point at a square, a card or a button | Click, or drag from one place to another | Right-click, or click what you lifted | E |
| Keyboard | W A S D or the arrows | Space or Enter | Escape or Backspace | E |
| Pad | Left stick or d-pad | South (A) | East (B) | RB |

A console button acts when a press lifts on the button it went down on. A
board pick starts where the press lands. Tic-tac-toe and Reversi use just
that square. In games with movable pieces or cards, tap the piece and then
its destination, or drag it there. Touch input belongs to the seated player's
place, and only that player's console answers their buttons.

While choosing, ‹ and › browse, and so do a swipe across the glass (toward your
left for the next game), a tap on a pip and the left and right keys; PLAY, a tap
on the ring and Space, Enter or South play the game browsed. Any seated player
chooses. While a game is shown, GAMES goes back to choosing and NEW GAME starts
the game shown afresh (chess sets every piece back, a solitaire deals again), from
any seated player's console. A two-player game seats the near and far places; a
player at the left or right place watches it and works its console. In chess, on your
side's turn with the board at rest, a pick on your piece lifts its body, which
hovers over your cursor; a pick on another square sets it down there. The
game's own apply path relocates the move (a captured piece's body is released,
a castling rook stands on its square, a pawn on the last rank comes back as a
queen) and the settled board is judged. An arrangement judged illegal, a
set-down or a piece knocked over alike, is put back as the last legal one stood,
every body standing on its square again. The computer plays the side whose
chair stands empty (Black when no one sits at all, neither when both chairs are
taken), and its move stands its piece's body on the new square to settle and be
judged like yours. In Klondike and FreeCell, the
pointer reaches any card of a fan and the keys stand on a column's last card;
a pick on a face-up card lifts it and every card after it, and a pick on
another pile plays the run there.

In Sudoku, the station deals an easy puzzle the first time it shows the game,
laying it a row a tick. A pick on a cell moves your cursor there, and a pick on
your cursor's cell steps its digit on (1 to 9, then empty). A pick on a pad
digit writes it in your cursor's cell, or toggles it as a pencil mark while
PENCIL is lit; ERASE clears the cell; a level deals a new puzzle of that level,
and NEW GAME another of the same. With the keys or a pad, step the cursor and
pick to step its digit on; the cancel button clears the cell. Both chairs play
one board, sharing the pad and its PENCIL.

In Crazy Eights, the near chair plays SOUTH and the far chair NORTH; the computer
plays WEST and EAST and any seat whose chair stands empty. The station deals the
first hand the first time it shows the game. Point at a card of your hand, or
step along it with the keys, and pick on your turn to play it: a card of the
suit or rank to follow, or an eight. After an eight, step through the suits on
the status line and pick to name one. Point at the stock, or step ahead to it,
and pick to draw, or to pass once nothing is left to draw. Between hands a pick
deals the next, and NEW GAME starts a new match.

**Choosing a CPU level in tic-tac-toe, checkers and Reversi.** Tap the score strip
marked **TAP CPU** or press Cancel to cycle through five levels. A press on
the strip changes the level once, even if you slide onto the board before
lifting. The strip shows the number and name. Each game at each station
starts on **3 Normal** and remembers its level through rematches and seat
changes. The same rules apply to every player.

| Level | Tic-tac-toe | Checkers | Reversi |
|---|---|---|---|
| 1 Beginner | Finishes a winning line. | Takes a chance to crown a man. | Picks a legal square. |
| 2 Easy | Looks for an immediate block on half its decisions. | Favours advancing and taking kings. Checks for a direct reply along the move's path on 75% of decisions. | Favours more flips and looks for corners on half its decisions. |
| 3 Normal | Always looks for a block after checking for a win. | Always checks the direct reply and looks in every direction on 10% of decisions. | Values edges and corners. Watches for risky squares beside open corners on 75% of decisions and weighs replies on 20%. |
| 4 Advanced | Builds threats on intersecting lines. | Looks for a second jump. Checks the landing square in all directions on 80% of decisions and along its path otherwise. | Always watches the squares beside open corners. Weighs replies, including corner giveaways and forced passes, on 60% of decisions. |
| 5 Hard | Weighs both players' open lines and defends against opposite-corner forks on the classic board. | Considers captures against the whole side, protects kings, guards the home row early and values mobility as pieces come off the board. | Always weighs replies. With more than eight squares left, also values its own options and avoids leaving discs exposed to empty squares. |

In tic-tac-toe, the near chair plays X and the far chair O, and the computer
plays a mark whose chair stands empty. Tap a cell on your turn to claim it, or
step the cursor with the keys and pick. Once a game is won or drawn, a pick
anywhere on the board starts the next, and the mark that did not start the last
moves first.

In checkers (English draughts), the near chair plays Red and moves first.
The far chair plays White. The computer plays a side whose chair stands empty.
Tap a movable piece and then its destination, or drag it there. You can drag
a piece even if you already selected it. Tap it again to release it.
If a jump is available you must capture, but may choose any available jump.
The jumping piece stays selected until it finishes the sequence. A man
moves and jumps forward. Reaching the far row crowns it and ends the turn,
even if the new king could jump backward. A side with no legal move loses.
Pick the board after a result to start another game.

The station applies the [WCDF rules of play](https://wcdf.net/rules/rules_of_checkers_english.pdf)
with fixed chair colours and automatic draws. It declares a draw when the same
position with the same side to move appears for the third time, or after each
side makes 40 consecutive king moves without a capture.

In Go, the near chair plays Black, which moves first, and the far chair White;
the computer plays a side whose chair stands empty. The board is the full
nineteen lines. Tap a point on your turn to play a stone there, or step the
cursor with the keys and pick; the cancel button passes. A group whose last
liberty you take is lifted, a stone with no liberty that captures nothing is
refused, and a single stone just captured may not be retaken at once (ko). Two
passes in a row end the game, which is counted by area: your stones plus the
empty points only your stones reach, with 7.5 points to White. Stones left on
the board count as alive, so capture dead stones before passing. After the count
each side's area is shaded on the board, and a pick starts the next game. The
last stone played shows brighter.

In Sternhalma (Chinese checkers), each place plays the point of the star nearest
it with ten marbles in its own colour: cyan at the near chair, amber at the left,
pink at the far and green at the right. A game is two sides, near and far, unless
someone sits at the left or right place before its first move, when it is four;
the computer plays every side whose chair stands empty. Pick one of your marbles
on your turn to select it, and every hole it can reach lights: an empty hole a
step away, or any hole a chain of hops over single marbles of any colour lands
in. Pick a lit hole to move there, or another of your marbles to change the
selection; the cancel button lets the selection go, or passes with nothing
selected. A marble that reaches the opposite point may move within it but never
leave it. The first side with all ten marbles in the opposite point wins, and
the game is drawn after 1,200 moves. The last move's two holes show brighter, and a pick starts the next
game once one is decided.

In backgammon, the near chair plays White, whose home board lies at its right,
and the far chair Black; the computer plays a side whose chair stands empty. Each
game opens with each side rolling one die, the higher moving first with both. On
your turn a pick rolls the dice, or a pick on the cube in the bar's middle offers
to double; facing a double, a pick takes it and the cancel button drops the game,
losing the stake as it stood. Once rolled, pick one of your checkers (or your bar)
and every point it can move to by a die you have left lights, the tray when it can
bear off; pick a lit point to move there. A checker landing on a lone checker of
the other side sends it to the bar, a side with a checker on the bar must enter it
first, and checkers bear off once all fifteen are home. A turn must use as many
dice as it can, and the higher die when only one can be used, so a step that would
waste a die is refused; the turn passes by itself once its dice are used or none
can be. The first side to bear off all fifteen wins the stake, twice it for a
gammon (the other side has borne off none) and three times for a backgammon (the
other side also has a checker on the bar or in the winner's home board). The
score line keeps each side's points and the cube's stake, each tray shows its
side's pip count, and the points the last turn moved between show brighter.

Spider is played on two decks, with one, two or four suits (four unless the world
authors fewer). Ten columns are dealt, 54 cards with only each column's last face
up, and 50 wait in the stock. Move a card, or a run of one suit in descending
order, onto a card one rank higher of any suit or onto an empty column; pick the
stock to deal one card onto every column, which it refuses while any column
stands empty. A finished run from king to ace of one suit leaves for the finished
places, and eight of them win. The 104 cards are bodies, so a world stands Spider
at as many stations at once as its body capacity admits; another station shows
that Spider is playing at another table until one stops.

Hidden ranks is the two-army game of concealed ranks on a ten by ten board with two
lakes in its middle. The near chair plays red, which moves first, and the far chair
blue; the computer plays a side whose chair stands empty, and decides only from what
that side's seat may know. Each side has forty pieces, upright tiles in its colour
whose rank faces their owner: a flag, six bombs, a marshal (10), a general (9), two
colonels (8), three majors (7), four each of captains (6), lieutenants (5) and
sergeants (4), five miners (3), eight scouts (2) and a spy (S). A game opens with
each army dealt in a shuffled arrangement on its own four back rows: pick one of your
pieces and then another to swap their ranks, pick SHUFFLE on your line to deal your
army afresh, and READY once it suits you (with the keys, step back off your back row
onto the line). The other side sees none of it. Once both are ready, on your turn
pick a piece to select it, and every square it can go to lights for you alone; pick a
lit square to move there. A piece steps one square along a row or column, a scout
runs any number of empty squares and may strike at the end of its run, and bombs and
the flag never move; no piece enters a lake. Moving onto an enemy strikes it: both
ranks are shown to both sides (a struck piece's back shows its rank from then on), the
higher rank wins and equal ranks both leave the board. The spy takes the marshal only
when the spy strikes, a miner takes a bomb that any other striker falls to, and
striking the flag wins. A side that cannot move loses (neither able to move is a
draw), and no piece may move between the same two squares more than three times
running. When the game ends every rank is shown, and a pick starts the next.

Poker is no-limit Texas hold'em for two to four players, one at each place that
sits down, the computer at every empty chair. Each seat sees only its own two
cards; the button, the blinds, the flop, turn and river follow, and a hand ends at
the showdown (the best five of the seven cards) or when every other seat folds,
side pots split among the seats each covers. On your turn your console's buttons
fold, check or call, raise by the least raise, half the pot or the pot, or put in
everything.

In dominoes, draw dominoes is played on a double-six set of 28 tiles (set size,
hand size and target score are authored parameters) for two to four players,
with the computer at every empty chair. Point at a tile of your hand or step
along it with left and right, and pick on your turn to play it onto the matching
end; if a tile fits both distinct open ends, step or point left or right and
pick to choose the end, or cancel to keep it. Point at the boneyard (or press
ahead) and pick to draw when you cannot play, or to pass once the boneyard is
empty. A hand ends when a seat plays its last tile or all seats pass in a row;
the winner scores the pips left in the other hands toward the target score, and
a pick deals the next hand.

In Snake, one snake spawns for each seated chair: alone it plays classic Snake
for the station's best score, and with two to four seated players the last snake
moving wins (field size, walls or wrap, starting speed and acceleration are
authored parameters, with no length cap). Each snake steps on real-time beats of
the world's tick; turn with the stick, d-pad, keys or a swipe across the glass,
and two quick turns between beats are both kept through sub-tick input ingress.
Running into a wall (when not wrapping), yourself or another snake ends your
snake; once the round ends, a pick or NEW GAME starts the next.

## From the console

| To | Console line |
|---|---|
| Play a game | `station.game <i> chess`, `klondike`, `freecell`, `sudoku`, `crazy-eights`, `tic-tac-toe`, `checkers`, `hearts`, `go`, `sternhalma`, `backgammon`, `spider`, `poker`, `mancala`, `reversi`, `hidden-ranks`, `dominoes` or `snake` (the station's number, 0 for the first, as every station command takes) |
| Go back to choosing | `station.games <i>` |
| Read every station's game and chooser | `world.state gameStationGame` (-1 while choosing), `gameStationBrowse`, `gameStationTitle`, `gameStationStatus` (one cell a station), `gameStationPipInkOf<i>` |
| Read who sits where and their presses | `world.state gameStationChairOf<i>`, `gameStationEdgesOf<i>`, `gameStationPointerOf<i>`, `gameStationPressOf<i>`, `gameStationStartOf<i>` (the original point for a press or drag) |
| Touch a station from a script | `source.contact <id> down <x> 3 <z> 0 -1 0`, then `up` at the same place (a world ray straight down onto the glass) |
| Read chess at the glass | `world.state chessCursorOf<i>`, `chessPickedOf<i>` (each keyed by chair, as every board game's `<game>CursorOf<i>` and `<game>PickedOf<i>`), `chessStationRingCodeOf<i>` |
| Read the holodeck's pieces | `world.state chessShown` (1 while a station's pieces stand), `chessLive` (1 a piece the game wants), `chessAt` (the mark of the square each was last stood on), `chessPieceCellOf<i>` (the game's squares) |
| Read a station's turns played | `world.state chessStationPlies<i>`, `chessStationGames<i>` (games a self-playing station set up afresh) |
| Move in a station's chess | `chess.move <i> 11 27` (e2 to e4) |
| Start a station's chess afresh | `world.state.cell.set chessFreshOf<i> request 1` |
| Deal or move in Klondike or FreeCell | `klondike.deal <i> 1`, `klondike.draw <i>`, `klondike.move <i> <from> <to> <card>`, `freecell.deal <i>`, `freecell.move <i> <from> <to> <card>` (each takes the station's number, 0 for the first) |
| Read a station's Klondike | `world.state klondikeStage` (0 waiting, 1 gathering, 2 dealing, 3 playing, 4 won), `klondikeHandNo`, `klondikeScore1` (one cell a station), `klondikeAct1Of<i>` (the seat's inbox: `result` 1 played, -1 refused, and `taken`), `world.state klondikePile2Of<i>`, `klondikeDown2Of<i>` (a column's face-down part; a card lies face down exactly when it is in `klondikeStockOf<i>` or a face-down part) |
| Read a station's FreeCell | `world.state freecellStage`, `freecellHandNo` (one cell a station), `freecellAct1Of<i>`, `world.state freecellPile8Of<i>` |
| Read where each card lies | `world.state klondikeStationSlotOf<i>` (a card's slot: twice the layout's slot, one more face down), `klondikeStationCardAtOf<i>` (a slot's card), `klondikeStationSeatZone` and the other `klondikeStationSeat…` rows (one cell a station); FreeCell's are `freecellStation…` |
| Deal or move in Sudoku | `sudoku.deal <i> <level>` (0 easy, 1 medium, 2 hard), `sudoku.move <i> <cell> <digit>` (cell row * 9 + column from the near chair's top left; digit 0 clears), `sudoku.mark <i> <cell> <digit>` |
| Read a station's Sudoku | `world.state sudokuStatus`, `sudokuLevel`, `sudokuFilled`, `sudokuClashes`, `sudokuResult` (one cell a station), `world.state sudokuCellOf<i>`, `sudokuGivenOf<i>`, `sudokuMarksOf<i>`, `sudokuClashOf<i>`, `sudokuCursorOf<i>` |
| Play a station's Crazy Eights | `crazy-eights.play <i> <seat> <card>` (seat 1 SOUTH to 4 EAST, card suit * 13 + rank - 1), `crazy-eights.suit <i> <seat> <suit>`, `crazy-eights.draw <i> <seat>`, `crazy-eights.pass <i> <seat>`, `crazy-eights.deal <i>`, `crazy-eights.match <i>` |
| Read a station's Crazy Eights | `world.state crazyEightsStage`, `crazyEightsTurn`, `crazyEightsSuit`, `crazyEightsNaming`, `crazyEightsScore1` to `4` (one cell a station), `world.state crazyEightsDiscardOf<i>`, `crazyEightsHand1Of<i>` (backs to whoever does not hold the seat), `crazyEightsRack1Of<i>` (the places a hand lies at), `crazyEightsPlacesOf<i>` (each place's cursor) |
| Play a station's Hearts | `hearts.pass <i> <seat> <card>` (seat 1 SOUTH to 4 EAST; a picked card again takes it back), `hearts.play <i> <seat> <card>`, `hearts.deal <i>`, `hearts.match <i>` |
| Read a station's Hearts | `world.state heartsStage`, `heartsTurn`, `heartsPassBy`, `heartsTrickNo`, `heartsScore1` to `4`, `heartsRound1` to `4` (one cell a station), `world.state heartsTrickOf<i>`, `heartsWon1Of<i>`, `heartsHand1Of<i>` (backs to whoever does not hold the seat), `heartsTray1Of<i>` (a seat's picked cards, backs likewise), `heartsRack1Of<i>`, `heartsPassRack1Of<i>`, `heartsPlacesOf<i>` |
| Play a station's tic-tac-toe | `tic-tac-toe.move <i> <mark> <cell>` (mark 1 X, 2 O; cell row * 3 + column from the near chair's top left), `tic-tac-toe.new <i>` |
| Read a station's tic-tac-toe | `world.state ticTacToeTurn`, `ticTacToeWinner`, `ticTacToeXWins`, `ticTacToeOWins`, `ticTacToeDraws` (one cell a station), `world.state ticTacToeBoardOf<i>` |
| Read a station's Reversi game | `world.state reversiTurn` (1 Black, 2 White), `world.state reversiPositionOf<i>` (counts, legal squares as a bit mask, passes and result), `world.state reversiBoard<i>` |
| Choose a CPU level | `tic-tac-toe.difficulty <i> <level>`, `checkers.difficulty <i> <level>` or `reversi.difficulty <i> <level>` (1 beginner, 2 easy, 3 normal, 4 advanced, 5 hard) |
| Play a station's checkers | `checkers.move <i> <side> <from> <to>` (side 1 Red, 2 White, squares row * 8 + column, row 0 nearest the near chair and column 0 at its right), `checkers.new <i>` |
| Read a station's checkers | `world.state checkersTurn`, `checkersChain`, `checkersWinner`, `checkersWins1`, `checkersWins2`, `checkersDraws` (one cell a station), `world.state checkersCellOf<i>` (each square's piece), `checkersPieceCellOf<i>`, `checkersKingOf<i>`, `checkersLive` (which men and crowns stand) |
| Play a station's Go | `go.move <i> <side> <point>` (side 1 Black, 2 White; point row * 19 + column, row 0 nearest the near chair and column 0 at its left), `go.pass <i> <side>`, `go.resign <i> <side>`, `go.new <i>` |
| Read a station's Go | `world.state goTurn`, `goWinner`, `goPasses`, `goKo`, `goCaptures1`, `goCaptures2`, `goArea1`, `goArea2`, `goWins1`, `goWins2` (one cell a station), `world.state goBoard<i>` (each point's stone: 0 empty, 1 Black, 2 White) |
| Play a station's Sternhalma | `sternhalma.move <i> <side> <from> <to>` (side 0 cyan, 1 amber, 3 pink, 4 green; holes numbered row by row from the near point's tip, each row from the near player's right), `sternhalma.pass <i> <side>`, `sternhalma.new <i>` |
| Read a station's Sternhalma | `world.state sternhalmaTurn`, `sternhalmaWinner` (-1 playing, a side, 6 drawn), `sternhalmaMoves`, `sternhalmaSidesOf`, `sternhalmaRefusal`, `sternhalmaWins0` to `sternhalmaWins5` (one cell a station), `world.state sternhalmaBoard<i>` (each hole's marble plus one, 0 empty), `sternhalmaMarbleOf<i>` (each marble's hole) |
| Play a station's backgammon | `backgammon.roll <i> <side>`, `backgammon.move <i> <side> <from> <die>` (side 1 White, 2 Black; points 0 to 23 along White's way home, 24 the side's bar), `backgammon.double <i> <side>`, `backgammon.take <i> <side>`, `backgammon.drop <i> <side>`, `backgammon.new <i>` |
| Read a station's backgammon | `world.state backgammonTurn`, `backgammonDie1`, `backgammonDie2`, `backgammonLeft1`, `backgammonLeft2`, `backgammonBar1`, `backgammonBar2`, `backgammonOff1`, `backgammonOff2`, `backgammonCube`, `backgammonOwner`, `backgammonOffer`, `backgammonWinner`, `backgammonPoints`, `backgammonScore1`, `backgammonScore2`, `backgammonRefusal` (one cell a station), `world.state backgammonPointOf<i>` (each point's checkers, White's positive), `backgammonSpotOf<i>` (where each checker stands) |
| Play a station's Spider | `spider.deal <i>`, `spider.draw <i>`, `spider.move <i> ...` (the station's number first, as every station command takes; `help spider.move` names the piles) |
| Play a station's poker | `poker.fold`, `poker.call`, `poker.raise`, `poker.allin` (a station and a seat), `poker.deal <i>`, `poker.match <i>` |
| Play a station's hidden ranks | `hidden-ranks.shuffle <i> <side>`, `hidden-ranks.swap <i> <side> <a> <b>`, `hidden-ranks.ready <i> <side>` (side 1 red, 2 blue; pieces 0 to 39, piece k on the side's k-th home square), `hidden-ranks.move <i> <side> <from> <to>` (squares row * 10 + column, row 0 nearest the near chair and column 0 at its right), `hidden-ranks.new <i>` |
| Read a station's hidden ranks | `world.state hiddenRanksPhase` (0 arranging, 1 playing, 2 over), `hiddenRanksTurn`, `hiddenRanksWinner` (3 a draw), `hiddenRanksReady1`, `hiddenRanksReady2`, `hiddenRanksMoves`, `hiddenRanksWins1`, `hiddenRanksWins2`, `hiddenRanksDraws` (one cell a station), `world.state hiddenRanksCellOf<i>` (each piece's square, -1 off the board), `hiddenRanksShownOf<i>` (each struck piece's rank), `hiddenRanksRank1Of<i>` and `hiddenRanksRank2Of<i>` (a side's ranks, read by its seat alone) |
| Play a station's dominoes | `domino.play <i> <seat> <tile>`, `domino.play.left <i> <seat> <tile>`, `domino.play.right <i> <seat> <tile>`, `domino.draw <i> <seat>`, `domino.pass <i> <seat>`, `domino.deal <i>`, `domino.match <i>` |
| Read a station's dominoes | `world.state dominoStage`, `dominoTurn`, `dominoLeftEnd`, `dominoRightEnd`, `dominoCount`, `dominoWinner`, `dominoScore1` to `4`, `dominoYardCount` (one cell a station), `world.state dominoBoardOf<i>`, `dominoHand1Of<i>` (backs to whoever does not hold the seat), `dominoRack1Of<i>`, `dominoHoloLive` |
| Play a station's Snake | `snake.turn <i> <seat> <dir>` (dir 0 east, 1 south, 2 west, 3 north), `snake.new <i>` |
| Read a station's Snake | `world.state snakeStage`, `snakeMode`, `snakeWinner`, `snakeBest`, `snakePeriod`, `snakeFood`, `snakeScore1` to `4`, `snakeLen1` to `4`, `snakeAlive1` to `4` (one cell a station), `world.state snakeCellOf<i>` |

## Cost

A world of stations costs at most what one station's costliest change costs, once for every station that makes it:
every rule sweeps the stations, so a change at one station wakes its bindings alone, a game no station shows costs
nothing, and an idle station's rules, judged by change, do no work. Two instruments read it:

- **The price sheet** the World admits, from the compiled document with `puck compile <world> --output
  <scratch>/<world>.world.json --budget <lines>` (a document written outside the source tree keeps it clean; `world.budget.rules` reads the same sheet live).
  Its realistic tick is what recurs every tick plus the dearest answer any one line gives a change at every station at
  once; the sheet lists each line's answer
  (`answers to one tick's changes`), and a line whose one change opens every station's bindings names the read that
  shares it. Readings on the RTX 2060's calibration:

  | | Work units a tick | Realistic tick | Dearest change |
  |---|---|---|---|
  | One station (game-station-root) | 9,778,910 | 0.921 ms | `go-station-stone`, every stone of a board at once |
  | Twelve stations, each a computer game (the stress lab) | 34,202,299 | 6.442 ms | `sudoku-clash`, a digit at every station |
  | The gallery booted alone with twelve stations | 36,582,796 | 6.714 ms | `sudoku-clash` |
  | The official world | 37,796,812 | 6.649 ms | `sudoku-clash` |

- **What a tick spends**: `world.budget.rules --spent` (each rule's evaluations, firings and the evaluations a
  station's guard closed, `guarded=`) and `puck bench world worlds/debug/labs/board-games-stress.puck` (the whole tick
  headless). The stress lab's idle tick is 1.2 ms on the RTX 4070 machine under the quiet lease; its rules' work is
  mostly the computer players weighing moves (Go, Sternhalma and backgammon each spread a turn's weighing over ticks,
  `goWeighSpan` points a tick and the like), and a side whose turn it is not costs only its guard.

Tic-tac-toe shares the line geometry and score lookup across tables. It keeps a single signed count per line
and ranks cells once per CPU turn. Checkers caches legal directions as bit masks for each piece and uses them
for move requests, selection and CPU play. Its paced `argmax` visits six of 48 candidates a tick and restarts
if the board or difficulty changes. It shares three masks of the current position across all candidates, one
for each colour and one for kings. Each Checkers square records which cursors, selection
and last-move highlights it holds. A change updates the squares the highlight leaves and reaches.

[Reversi](../standard/games/reversi/rules.puck) shares one 8×8 geometry across tables.
Each table caches the two colours and legal squares as 64-bit masks. The CPU examines
one legal square per tick and restarts when the position or level changes. It uses
the same capture and mobility calculations as the move rules. One `writeSet` places
a disc and flips every bracketed line together.

[`board-computer.puck`](../standard/games/board-computer.puck) provides the level scale, the table's setting
and deterministic move ranking. Each game supplies its tactics and the value of a close choice. A single
draw per decision determines which threats the CPU looks for across all candidates. A separate draw per
candidate lets lower levels vary close choices. Each step below Hard allows up to four more points of
variation in tic-tac-toe or five in checkers and Reversi. At Hard only ties vary. The draws depend on the table, rematch
and move number, so a human taking longer to move has no effect on the choice.

A chair's pointer can move every tick, so each place copies it alone
(`game-station-pointer-<place>`, one cell); its buttons' rule reads the copy and so is judged only when they change.

The tick admits the rules a quarter of its period on the slowest device the world authors (`WorldRuleTimePricing`;
`world.budget.rules` prints each device's time). A line whose firing does not provably close its own gate (a Level
gate that holds fires again, such as a deal gathering four cards a tick) is charged a firing for every station. A piece
rule reads the piece's own cells (`chessPieceCellOf[$member][$each]`), which a
move of one piece reaches for that piece's binding alone. Every cell a firing
writes is priced (about 512 units), so a game switch is one firing of the
pool's door (`holodeckShow`, two cells) however many tokens the pool stands,
and a body at rest costs nothing: each lifecycle and pose rule closes its own
gate. A piece's square is read when its own body comes to rest
(`fact(placement, $each, Resting)`, a fact the host versions per placement), so
a settle reads only the pieces that moved; the en-passant check reads the
sliders' rays over an occupancy mask (`boardSlide`) rather than copying the
board. A put-back or a fresh game stands every body again by flipping one
parity the pose rule folds into each body's last pose, rather than marking each
body; the fresh-game door writes only what something reads before the judge's
first settled pass; the search's own lines (`search(ply) > 0`) are priced with
the search, not the tick; and a pose rule's arrival deadline wakes only the
bodies it is due for. What an idle station spends is a different number: its
rules are judged by change, so at rest they do no work.

## Tests

[`klondike-tests.puck`](../debug/klondike-tests.puck) and
[`freecell-tests.puck`](../debug/freecell-tests.puck) hold the Klondike and FreeCell scenarios on
stations of their own, reading only what every seeded deal shares;
`freecell-tests.puck` also stands two stations and claims a game at one never
touches the other; `klondike-tests.puck` also claims the cards stand while
Klondike is shown and are released when chess is. [`chess-tests.puck`](../debug/chess-tests.puck)
holds holodeck chess: the pieces materialize and are read as the start, a
seated player's physical move is accepted and the computer's reply lands, an
illegal one is put back, and a game switch releases the pieces. The stress
lab claims every station plays its turns. The Sudoku lab
([`../debug/labs/sudoku.puck`](../debug/labs/sudoku.puck)) holds Sudoku's: a
level's deal, clashes marked and cleared, a given cell refusing a move, pencil
marks, and a scrambled deal played through to solved.
[`crazy-eights-station-tests.puck`](../debug/crazy-eights-station-tests.puck) holds
Crazy Eights at the glass: the deal and every rack, a seated player holding
SOUTH's hand, a pick playing the card under the pointer, an eight naming the
suit on offer, a draw from the stock, the far chair playing NORTH, NEW GAME and
going back to the games putting the cards away; the game's own rules are
[`crazy-eights-tests.puck`](../debug/crazy-eights-tests.puck)'s.
[`game-station-chooser-tests.puck`](../debug/game-station-chooser-tests.puck)
holds the chooser and touch: every way to browse and play, GAMES, a finger slid
off a button, a finger from a player standing at the table, the far and left
places' own consoles, a finger on another place's console pressing nothing, the
pointer and the keys, and a finger playing tic-tac-toe.
[`tic-tac-toe-station-tests.puck`](../debug/tic-tac-toe-station-tests.puck) holds
tic-tac-toe at the glass, and
[`tic-tac-toe-tests.puck`](../debug/tic-tac-toe-tests.puck) and
[`tic-tac-toe-cube-tests.puck`](../debug/tic-tac-toe-cube-tests.puck) its rules on the
classic board and the four-a-side cube.
[`tic-tac-toe-layers-tests.puck`](../debug/tic-tac-toe-layers-tests.puck) checks both
vertical runs of three on a four-layer board.
[`tic-tac-toe-exhaustive-tests.puck`](../debug/tic-tac-toe-exhaustive-tests.puck)
checks all 16,167 legal moves from the 4,520 playable classic positions with X starting.
[`board-difficulty-tests.puck`](../debug/board-difficulty-tests.puck) compares
each pair of neighbouring levels over 200 tic-tac-toe games and 100 checkers games,
split evenly between seats. It also checks for refused moves and compares the CPU's
capture predictions on each settled board with the legal jump directions.
[`reversi-tree-tests.puck`](../debug/reversi-tree-tests.puck) checks the number of sequences and
Black's total disc count at every depth through the 8,200 six-move openings.
[`reversi-difficulty-tests.puck`](../debug/reversi-difficulty-tests.puck) runs 100 games per
adjacent pair, 50 with each colour. Every level must outscore the one below it, with
no rejected moves or missing discs.
[`checkers-station-tests.puck`](../debug/checkers-station-tests.puck) holds
checkers at the glass (the men standing, a tap selecting and moving a man, a
drag, a crown standing on a king, the men put away), and
[`checkers-tests.puck`](../debug/checkers-tests.puck) its rules: steps,
refusals, compulsory and chained captures, crowning, a king stepping back, the
computer capturing and moving when every move is exposed, a game played through
and a new game. [`go-station-tests.puck`](../debug/go-station-tests.puck) holds Go
at the glass (the computer playing both empty chairs, a pick playing Black and
the computer answering, the cancel button passing, a pick starting the next game,
the count shading each side's area), and [`go-tests.puck`](../debug/go-tests.puck)
its rules on a five-line board: placing, refusals, capture at its own table,
suicide, ko and its retaking, passes and the area count, resignation, a new game,
and the computer capturing and opening.
[`sternhalma-station-tests.puck`](../debug/sternhalma-station-tests.puck) holds
Sternhalma at the glass (the computer playing both empty chairs, a player at the
left place making the game four sides, a pick selecting a
marble and lighting its reach, a pick moving it, the cancel button, a pick starting
the next game), and [`sternhalma-tests.puck`](../debug/sternhalma-tests.puck) its
rules: steps, hop chains, refusals, the target point kept, the win, four sides,
and the computer playing a game through to a win.
[`backgammon-station-tests.puck`](../debug/backgammon-station-tests.puck) holds
backgammon at the glass (the computer playing both empty chairs, a pick rolling, a
pick selecting a checker and lighting where it can go, a pick moving it, the
cancel button, a pick on the cube offering a double the computer takes, a pick
starting the next game), and [`backgammon-tests.puck`](../debug/backgammon-tests.puck)
its rules: the opening roll, steps, blocked points, hitting, entering from the
bar, the use-both and higher-die rules, bearing off, gammons and backgammons,
doubles, a roll that cannot be played, the cube taken and dropped, and the
computer playing a game through.
[`spider-tests.puck`](../debug/spider-tests.puck),
[`spider-station-tests.puck`](../debug/spider-station-tests.puck) and
[`spider-tables-tests.puck`](../debug/spider-tables-tests.puck) hold Spider's
rules, its glass and the quota of stations that stand it at once;
[`hidden-ranks-tests.puck`](../debug/hidden-ranks-tests.puck) holds hidden ranks'
rules (the deal, swaps, the setup's end, steps, refusals, the scout's run and strike,
strikes, the spy, miner, bomb and flag, the side left unable to move, the two-squares
rule, a new game, and the computer arranging, taking and playing);
[`hidden-ranks-station-tests.puck`](../debug/hidden-ranks-station-tests.puck) its
glass (the computer at both empty chairs, a seated player's selection and swap,
READY and a move, the cancel button, the pieces put away); and
[`hidden-ranks-disclosure.puck`](../debug/hidden-ranks-disclosure.puck) is the
noninterference fixture (`puck disclosure`) that changes red's ranks and holds that
blue's seat is handed the same bytes.
[`poker-tests.puck`](../debug/poker-tests.puck),
[`poker-computer-tests.puck`](../debug/poker-computer-tests.puck) and
[`poker-station-tests.puck`](../debug/poker-station-tests.puck) hold poker's
betting, side pots, showdowns and computer, and its glass.
[`dominoes-tests.puck`](../debug/dominoes-tests.puck),
[`dominoes-station-tests.puck`](../debug/dominoes-station-tests.puck) and
[`dominoes-disclosure.puck`](../debug/dominoes-disclosure.puck) hold draw
dominoes' rules, its holodeck tiles and racks at the glass, and its
noninterference proof (`puck disclosure worlds/debug/dominoes-disclosure.puck`);
[`snake-tests.puck`](../debug/snake-tests.puck) and
[`snake-station-tests.puck`](../debug/snake-station-tests.puck) hold Snake's
uncapped growth, collisions, wrap, versus play, speed-up, best score, sub-tick
double-turn ingress and swipe steering at the glass. Run them with
`puck test <file> --reproduce --jobs 1`.
