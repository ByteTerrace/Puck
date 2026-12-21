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

## A hundred worlds in one node

Rooms, players and consoles as worlds need far more than the four that a node holds now (`worlds_most` in the [scheduler](../src/node/scheduler.puck)). The number alone is not enough.

**Memory.**

- A world of 256 KiB takes 512 KiB while it runs, with the [copy of its last completed state](../spec/budget.md#3-the-cpu-need), and its frames and one second of inputs. During an edit it takes that twice, because all worlds of an edit switch at one instant. A hundred such worlds need some 100 MiB. The `worlds` pool has 64 MiB.
- Each world maps the code of its plan for itself. A hundred rooms with one plan would hold a hundred copies in a `code` pool of 16 MiB. Map each plan once and count its users.
- A save copies the state of every world between two instants on the tick thread. For these worlds that is 25 MiB in one piece. Copying only the pages that changed since the last save would shorten it: their digests are already there.
- `--record` keeps 16 MiB for each world.

**The order of a tick.**

- Once every world of an instant has sealed its input, no world depends on another one until all have ticked. So the worlds of an instant can tick side by side, each on one core. Twelve consoles of 2 ms each take 24 ms on one core, more than the 16.7 ms of a tick, and 4 ms on eight.
- For that, each thread needs a [protected call](../spec/abi.md#9-a-fault-in-the-code-of-a-world) of its own for a tick, where there is one now. After a fault, the node may check and restore the states only once all worlds of the instant have ended their tick. A loop on several cores already runs alone if another one is under way.
- Sealing has work that grows with the square of the number of worlds. Each port finds its world by comparing family names. For each function that others ask, the node draws the order of the worlds with 16 hashes a tick at four worlds, and would need 10,000 at a hundred. Look names up only when a world starts, ends or takes a plan, draw one order for each instant, and go once over the open questions of all worlds instead of once for each function.
- The rest grows evenly. Two worlds of 4 KiB cost 1.6 µs an instant beside their own code (Ryzen 7 7800X3D, one core). A hundred would cost some 80 µs. Those numbers are of worlds that do almost nothing.

**The plan.**

- A port names a family, and is bound to the first world of that family. A hundred rooms of one family need a port that names one of them, and that a tick can bind anew. This is the second question below.
- The boot record lists every world. Nothing can start or end a world during play.
- An edit of one room changes the plan of all rooms, and one refusal refuses it for all. A node with a hundred worlds has to be able to switch those that belong together and leave the others.
- The launcher takes 48 worlds and 16 recordings, and the install record names 120 worlds.
- Frames show the first world only.

## Two questions for future worlds

**Who may know?** The old engine filtered each output separately and still showed private hands face up. Even a refusal could reveal that a hidden row existed. A sealed bid, a hidden role or a unit in fog must stay off an unauthorized machine. The same visibility rule must cover exports, shaders, replies, diagnostics, timing and answers from `puckc why`.

**Which worlds can meet during play?** A room needs to meet a player whose world did not exist when the room was built. A port needs to bind on arrival and release its place on departure. A crowded room may need a changing set of such connections.
