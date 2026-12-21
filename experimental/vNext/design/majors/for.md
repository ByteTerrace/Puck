# What it is all for

**This page ends** when each case below can be written in the language, or stands in a page of its own.

The owner, 08:53: keep in mind the kinds of things that the gallery does, the crossings between worlds, and the MMO. Moths and pinball are small beside them. The gallery is a building in the
present engine (`worlds/gallery` in this repository: 17,000 lines, its README tells what stands where). A zone, a dungeon, a card table, a hosted console, and *a player too* are worlds with an
authority of their own, which see each other, cross and hand over, up to a game of very many players.

The portals are meant to lead to fully fleshed out versions of our concept worlds (`worlds/concept`), and more: **Ambertide**, real-time strategy on a tidal shore; **Hearthlight**, turn-based strategy on hexes; **Lanternfray**, a brawl of four in a lantern court; **Undermoon**, side-on
exploration of a canyon at night. The owner: there is enough in place to see the vision; abstract it, and think imaginatively. The old engine shows where the engineering tried to go, and where it failed. Two readers are drawing both out now; their pages follow here.

Hold your part against these. In your hand-in, say which it serves, and which it would make harder.

## The gallery

| What it does | What it asks |
|---|---|
| **Two lifts** between four floors: call plates, a queue, doors that open and wait, one set of rules for both cars | (2) a script for each car, not one for the module. (4) the same rules for any number of cars: "adding a lift starts with the list of cars" |
| **The time field**: a player casts it, and for twelve seconds everything in it runs at a tenth of its speed, but the caster | (2) `wait 2 seconds` in whose time? A wait has to be able to count a clock of the thing itself |
| **Rentals**: 48 handheld consoles, each one of a kind, in its cubby or on loan to one body; one that leaves the floor or the world gives it back | (1) a name of a member of another population, both ends in step. (3) "on loan to exactly one". Who gives it back when the body is gone at once? |
| **Hosted consoles**: twelve decks and the handhelds, each a whole machine that runs only while somebody holds it | (6) instances that touch nothing of each other are free as a whole, not only loops. (7) an interpreter's `match` over opcodes is the hottest code there is |
| **Size**: the building stands at half and at twice its size; a floor makes you small, and a door fits only the small | (3), (8) a frame with a scale, everywhere the same arithmetic |
| **Portals**: twelve, each a mirror until it is wired, to whole games of other kinds; you see through them and walk through, and your player comes with you | [Crossings](#crossings-and-very-many) |
| **Light, water, shapes by distance, probes that carry light** | (8) this is what passes that compute are for, more than for game logic |
| **Games at tables**: chess, cards, a sealed auction, hidden roles, fog of war | (4) rules handed to a table. And [who may know](#two-things-that-the-ten-do-not-hold) |
| **Tuning by one name**, building while playing | A live edit must carry all of the ten |

## Behind the portals: what the concept worlds ask

Read out of `worlds/concept` and `worlds/games`; the armies and boss fights are thought further.

| What they need | Where it shows | Part |
|---|---|---|
| **Sequences, one for each thing**, begun, interrupted by a hit, stopped | a tide of five stages, brace and lift of 36 ticks, combos, a boss | 2, its second step |
| **Lives of a match.** All that belongs to one match, round or lot is put back in one stroke. Ambertide clears some forty fields for each unit by hand and guards against leftovers | six games | 1, 2: a group of state assigned its start values empties its populations, stops its scripts and voids their names |
| **Populations asked by owner and kind**, with a share for each owner: 60 units today, 8 players with 200 each and 500 shots tomorrow | sets of units stand as literal numbers, `44..56` | 1 |
| **An index that cannot drift**: unit to cell and cell to unit, sight stamped and taken back, bonuses that each source must take back itself | Ambertide, Hearthlight, Lanternfray | 1 and 3 in part; a kept index is a part of its own |
| **Grids**: neighbours, nearest, floods, distances; 48 × 48 cells with 21 fields today | written out three times by hand | 4, 5, 6 |
| **Long work over ticks**: at most n a tick, go on where you stopped, over the state as it was when you began | computer players, path fields | 2, 6 |
| **Trying a move by the real rules without making it**: one judge over the real state, over what a side remembers, over a trial | skirmish, chess, combat previews | 4 in part |
| **A clock of one's own**: a hit slows both fighters to a tenth for some ticks of the world | Lanternfray, and the gallery's time field | 2: the pace |
| **Progress that belongs to the player**, not to the world: maps, doors, a pack that is taken by one and still there for the next | Undermoon | crossings |

And three that are easily overlooked:
- **Two things in one tick.** Order decides in silence: the first in the loop takes the gem, the lower seat wins the tie, one who is struck down cannot strike back in the same tick. What is wanted is: all decide on the same state, then it is applied, and ties are drawn. A loop written so is also free for
  several cores (6). Whoever shapes a loop over things (1, 4, 6) keeps this in mind.
- **When a button was pressed**, not only that it was: a parry compares fractions of a tick. Input, replays and crossings have to keep that.
- **Eight ticks again within a frame**, for playing over a network: state that is quick to copy, and events that are not shown twice.

## Where the old engine tried to go, and failed

Read out of its plans, its history and its hazards; the deleted pages are in Git.

| It tried | What broke | So here | Part |
|---|---|---|---|
| Rules in the order of the document, each seeing the writes of those before it | 86,280 pairs in one world depended on that order; it never ran on more than one core | What a step reads is settled before what it writes is seen. Read sets come from the compiler, not from the author | 5, 6, 9 |
| Every rule looks every tick | 6,134 evaluations for 96 that did something | What waits costs nothing until it is due; near pairs come from an index in the library | 1, 2, 4 |
| Pools whose names could not be stored in a field | authors avoided them and made slots by hand; the next one in a slot took the credit for the last one's throw | A name is an ordinary value: stored, passed, queued, checked when it is used | 1 |
| Timers as phase numbers and `tick >= deadline`, 382 times | an edit moved them to other keys and rules fired again; countdowns were replaced by stored deadlines | The place of a script is named state that survives an edit, and it wakes by a deadline | 2 |
| A client predicts its own body alone | a grab, a hit, a pickup by two at once could not be made good | Any world must run again from a small copy | 1, 2 |
| Bodies near a seam arrive as floats | contact there does not replay | Only exact values with their tick cross; the one who receives decides what it takes | crossings |
| One merged document for a world | an edit of a colour built all again; 36 MB sent for one row; 70 million characters when all was expanded | Compile, install and send by function and by row; never expand as the form that is kept | 4, 7 |
| Templates that resolve names where they are used | an importer could capture them, and the mend broke incremental builds | A name is bound where it is written, and a version is known by what it was made from | 4 |
| Secrets filtered at each exit | hands drawn face up; a refusal told that a hidden row was there | Answers to "why", refusals, costs and times are reads too | 9, 8 |
| Explanations after the optimizer | locals were gone from the trace | Provenance is taken before anything is optimized | 9 |
| The worst case as the budget | it was true of no tick | Count what was done, and never let time change a result | 5, 6 |
| Hosted machines beside the tick | 13 % of it, mostly waiting, and in no budget | A machine is a unit that is stepped, priced and saved by itself | 6, 7 |

## Crossings, and very many

What is settled: only the source commits or aborts a crossing; the destination holds a place until that decision comes, through silence and restarts, and takes it in before it says so ([choice](../choice.md)).
A question does the hand-over today, one body in one struct.

- **A body crosses with all that belongs to it**: its place in (1) ends here and begins there, its scripts (2) go on where they stood or say that they cannot, what it holds comes along or goes back, its player's controls follow. Names of members are
  this world's own; `none` is right for now. Do not build anything that could never cross.
- **Thousands in one place.** What a tick costs must follow those who are there, not the room for them: a population of `..=4096` with 30 in it costs like 30. That is for (1), (5), (6) and prices.
- **Near ones first.** Who is shown to whom is an order by a rule of the author, over thousands, each tick: (4), (5), (6).
- **Any number of machines.** Two machines give the same bits, whichever end (7), however many cores (6), whichever card (8). One that joins late starts from a save and replays.
- **"Why" across a question** (9): the answer lies in another world's tick.
- **Long lives.** A world runs for months and is edited while it runs. Generations, script positions and saves must not wear out.

## Three things that the ten do not hold

They are not to be built today. They are here so that nobody builds against them.

- **Who may know what.** `export` shows to everyone. A hand of cards, a hidden role, a place in the fog must not leave the world that knows it, not even as something that a player's machine is only asked not to draw. So state will one day say who may see it, and everything that shows (exports, passes, answers,
  `why`) will have to respect it.
- **Worlds that come and go while playing.** A port names its world when it is composed. A room will have to see whoever walks in, and a player who is a world of their own has to be met by rooms that never heard of them. So a port will one day be bound at run time, and there may be a population of them.
- **The same code for any struct.** `T` is a number with lanes; a list, a queue, a sort or a grid of *things* is written again for each. Parts 1 and 4 show the need (a population's calls are the compiler's own; a sort by a rule sorts indices). Choose nothing that would keep `T` from being a struct one day.
