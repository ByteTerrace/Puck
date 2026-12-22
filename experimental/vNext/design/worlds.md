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

Rooms, players and consoles are to be worlds of their own. A node holds 120, as many as an install record names, and its own work for them grows evenly with their number. An instant of a counted run (`puck run <store> --ticks 2000`), of worlds with one plan, on the Steam Machine's processor (Zen 4, AMD Custom CPU 1772) while it ran other work too, best of three:

| World | Cores | 4 worlds | 25 | 100 |
|---|---:|---:|---:|---:|
| 64 bytes, code of 0.2 µs | 1 | 5 µs | 23 µs | 99 µs |
| | 8 | 5 µs | 23 µs | 46 µs |
| 1 KiB, code of 1 µs | 1 | 9 µs | 43 µs | 181 µs |
| | 8 | 8 µs | 17 µs | 59 µs |
| 8 KiB, code of 28 µs | 1 | 122 µs | 733 µs | 3.0 ms |
| | 8 | 49 µs | 147 µs | 0.52 ms |

So the node spends some 0.8 µs an instant on a world beside its code, on one core. What makes it so:

- The worlds of an instant tick [side by side](../spec/abi.md#8-a-loop-on-several-cores) once all of them have sealed their inputs, unless they take less than it takes to wake the helpers. The loops of a large world find the helpers that have no world left.
- A plan is mapped once, and its code leaves the `code` pool with the last world that runs it.
- A port knows its world by index. Names are looked up only once a world starts, ends or takes a plan.
- Each instant draws one order of the worlds that ask, and goes once over their open questions.
- A save [copies the states](../src/node/snapshots.puck) on a thread of its own while the worlds tick. For a hundred worlds of 256 KiB the tick thread now spends 0.03 to 0.13 ms on it once a minute. It was 2.3 to 3.7 ms when it copied them itself.

**What is missing, in memory:**

- A world of 256 KiB takes 512 KiB while it runs, with the [copy of its last completed state](../spec/budget.md#3-the-cpu-need), and its frames and one second of inputs. During an edit it takes that twice, because all worlds of an edit switch at one instant. A hundred such worlds need some 100 MiB of the 256 MiB in the `worlds` pool.
- A save holds a second copy of the state of every world, 25 MiB for these.
- `--record` keeps 16 MiB for each world, so the pool has room for some 15 recordings. The launcher plays 16.

**And in the plan:**

- A port names a family, and is bound to the first world of that family. A hundred rooms of one family need a port that names one of them, and that a tick can bind anew. This is the second question below.
- A world that ends during play frees its place, but one that was saved only with the next save, once a minute.
- An edit of one room changes the plan of all rooms, and one refusal refuses it for all. A node with a hundred worlds has to be able to switch those that belong together and leave the others.
- Frames show the first world only.

## A question that starts a world

A room, a dungeon or a duel begins with something that it is told, and ends with something that it tells. That is a [question and its answer](../spec/lang.md#ports) with time between them. So a world starts another one by asking it, and hears of its end by the answer. In [`cases/hall.puck`](../cases/hall.puck) eight duels go on at a time, and the only word for it is `new`:

```puck
world hall {
  rate 60
  port duels from new duel.play
  Hall(duels = duels)
  budget { cpu 128 KiB, gpu 1 MiB }
}
```

Without `new` all eight places ask one `duel`, which then declares `who: asker in 0..8` and plays one after another. The author holds no handle to a world, so none can leak: a world that nobody waits for ends. [The rules](../spec/input.md#a-question-that-starts-a-world) say how it is named, saved and resumed.

What decided the form:

- A crash can fall between any two saves. The question is in the state of the world that asks, so that state alone says which worlds there have to be. The node keeps no list of its own.
- The name of a world follows from its question. A replay starts the same worlds with the same dice.
- The node finds a started world by its name, never by the place that asked. A world that several worlds enter can later get its name from a key instead.

**After that**, each on its own:

- `port scores from duels.score`, with `input scores: [u32?; 8]`: place `i` reads the world that place `i` of `duels` started.
- A way to end a world from outside, for one that has stopped or that nobody wants any more: `duels[i].drop()` takes the question back.
- A world that several worlds enter and that outlasts each of them, such as a dungeon that somebody returns to or a player who is away. It should leave memory and keep its save. This needs a name that the author chooses, not the number of a question.
- A started world that asks one that lasts. The row of an asker is never freed today, so the rows would run out (`W015`).
- A seat that goes with a player from world to world.

## Two questions for future worlds

**Who may know?** The old engine filtered each output separately and still showed private hands face up. Even a refusal could reveal that a hidden row existed. A sealed bid, a hidden role or a unit in fog must stay off an unauthorized machine. The same visibility rule must cover exports, shaders, replies, diagnostics, timing and answers from `puckc why`.

**Which worlds can meet during play?** A room needs to meet a player whose world did not exist when the room was built. A port needs to bind on arrival and release its place on departure. A crowded room may need a changing set of such connections.
