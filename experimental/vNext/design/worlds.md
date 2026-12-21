# Worlds beyond the gallery

Imagine walking up to one of twelve paintings in the gallery, watching a game in progress and stepping through. The player, the room and the game can each be a world with its own authority. A map might follow the player through the painting. A rented console must stay behind.

## What the games ask

- **Ambertide.** Consider eight players commanding up to 200 units each on a tidal shore. One army must leave room for the others. A unit that moves between cells must disappear from the old cell’s index and take back exactly the sight it contributed. Hundreds of shots can arrive while the tide changes.
- **Hearthlight.** On a hex island, a computer player searches several moves ahead using only what its side remembers. A path search can span ticks. Limit the work per tick and keep the map the search began with, even as units move.
- **Lanternfray.** Two fighters land hits together. Decide both hits against the same state before applying either. If both reach for one prize, the game chooses how to break the tie. A parry needs the instant of a button press within a tick. A hit can slow both fighters’ clocks while the crowd moves at full speed.
- **Undermoon.** One visitor takes a pack in the canyon. It remains for the next visitor. On a return visit the first player remembers the map, which doors opened and which packs they took.

In the gallery, a time field slows everyone except its caster to a tenth of normal speed for twelve seconds. Each of 48 handhelds can have only one borrower. It must return to its cubby when the borrower leaves the floor, even if the borrower disappears through a portal. Each of twelve hosted consoles needs its own save and a share of the simulation budget.

## What went wrong in the old engine

Document order settled contests silently. The first fighter in a loop could knock out a rival before the rival could strike back. In one world, 86,280 pairs of rules depended on that order. In one measurement, only 96 of 6,134 rule evaluations did work.

When a slot changed hands, a new occupant could get credit for an old throw. An edit could restart a timer. Expanding a world into one document meant a color edit could rebuild the world and a change to one row could send 36 MB.

Predicting just the local player failed when two players grabbed one item. Floating-point coordinates at a boundary made contacts diverge on replay. A correction may require replaying eight ticks within one frame, including everyone who affected the grab, without playing the sound twice.

## Crossings and crowds

A [crossing](../spec/input.md#handing-a-thing-over) between machines must survive either machine restarting. The player needs controls and possessions at the destination. If an action cannot resume there, the player needs to know why. Other worlds watching that player need to learn where to look. A timeout alone cannot release a reserved place. See [agreement between worlds](choice.md).

With thousands of visitors, a room needs to find nearby players and rank them for each viewer without testing every pair. A room that runs for months must admit new arrivals while play continues. A machine joining late needs enough history to catch up from a save through edits made since that save.

## Two questions for future worlds

**Who may know?** The old engine filtered each output separately and still showed private hands face up. Even a refusal could reveal that a hidden row existed. A sealed bid, a hidden role or a unit in fog must stay off an unauthorized machine. The same visibility rule must cover exports, shaders, replies, diagnostics, timing and answers from `puckc why`.

**Which worlds can meet during play?** A room needs to meet a player whose world did not exist when the room was built. A port needs to bind on arrival and release its place on departure. A crowded room may need a changing set of such connections.
