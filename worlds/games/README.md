# Puck games

Game rules a table imports, as libraries: each emits no document of its own,
and a world expands its templates where the rows belong. The table, its pieces,
looks, seats and presentation stay in the world that stands it.

Chess and the card games are the standard's: chess in
[`../standard/games/chess/`](../standard/games/chess/), and Klondike, FreeCell,
Hearts and Crazy Eights over one shared deck in [`../standard/games/cards/`](../standard/games/cards/).
Each is a set of libraries a world composes as it needs
([the standard's games](../standard/README.md#games)). The games here move there
as they become reusable modules; Crazy Eights replaced the shedding game here,
and its station is the disclosure harness's card fixture
([`../debug/crazy-eights-disclosure.puck`](../debug/crazy-eights-disclosure.puck)).

Three hidden-information games, each the debug world's table and a fixture of
the [disclosure plan](../../docs/plans/disclosure.md)'s noninterference
harness. Each header names what a table expands, who reads which rows, and the
fixture's principals and hidden cells; each seat acts through its own sealed
inbox ([`../standard/sealed.puck`](../standard/sealed.puck)).

| Library | Game | The debug world's table |
|---|---|---|
| [`auction.puck`](auction.puck) | A sealed-bid auction of lots, the bids revealed at a fixed close | [`../debug/auction.puck`](../debug/auction.puck) |
| [`deduction.puck`](deduction.puck) | Social deduction: hidden roles, table talk, whispers, the moles' den and a sealed vote | [`../debug/deduction.puck`](../debug/deduction.puck) |
| [`skirmish.puck`](skirmish.puck) | A fog-of-war skirmish: hidden positions, line of sight, `knowledge` rows and two searching computer players | [`../debug/skirmish.puck`](../debug/skirmish.puck) |
