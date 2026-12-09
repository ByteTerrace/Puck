# Puck games

Game rules a table imports, as libraries: each emits no document of its own,
and a world expands its templates where the rows belong. The table, its pieces,
looks, seats and presentation stay in the world that stands it.

Chess is the standard's ([`../standard/games/chess/`](../standard/games/chess/)):
its vocabulary, rules, pieces and game-station presentation are separate
libraries a world composes as it needs ([the standard's games](../standard/README.md#games)).
The games here move there as they become reusable modules.

[`klondike.puck`](klondike.puck) and [`freecell.puck`](freecell.puck) are
patience as rules over piles, each one template a world expands where it wants
a game, which [`solitaire.puck`](solitaire.puck) collects and switches between.
[`patience-station.puck`](patience-station.puck) draws them on the standard's
game station ([`../standard/game-station.puck`](../standard/game-station.puck))
from their own state: the deck's cards, a holodeck pool posed into the slots the
piles name. The
holodeck itself is the standard's
([`../standard/holodeck.puck`](../standard/holodeck.puck)). The debug world's
station ([`../debug/game-station.md`](../gallery/game-station.md)) is the worked
example.

Four hidden-information games, each the debug world's table and a fixture of
the [disclosure plan](../../docs/plans/disclosure.md)'s noninterference
harness. Each header names what a table expands, who reads which rows, and the
fixture's principals and hidden cells; each seat acts through its own sealed
inbox ([`../standard/sealed.puck`](../standard/sealed.puck)).

| Library | Game | The debug world's table |
|---|---|---|
| [`auction.puck`](auction.puck) | A sealed-bid auction of lots, the bids revealed at a fixed close | [`../debug/auction.puck`](../debug/auction.puck) |
| [`shedding.puck`](shedding.puck) | A shedding card game: a draw pile under `Count`, hands under `Placeholder`, a public discard pile | [`../debug/shedding.puck`](../debug/shedding.puck) |
| [`deduction.puck`](deduction.puck) | Social deduction: hidden roles, table talk, whispers, the moles' den and a sealed vote | [`../debug/deduction.puck`](../debug/deduction.puck) |
| [`skirmish.puck`](skirmish.puck) | A fog-of-war skirmish: hidden positions, line of sight, `knowledge` rows and two searching computer players | [`../debug/skirmish.puck`](../debug/skirmish.puck) |
