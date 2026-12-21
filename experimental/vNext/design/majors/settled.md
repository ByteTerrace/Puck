# What was settled after the papers

**This page ends** with [the plan](README.md). The lead, 08:58. Where a paper and a page differ, the paper is right unless it says otherwise here.

**All.** What a paper asks for and nothing here refuses is agreed. First what stands alone, then the rest: hand in each step as commits that check by themselves. In each hand-in one line on [what it is for](for.md): which case it serves, which it would make harder.

**1 Populations.** As the paper: `[T; ..=N]`, `flock.Id`, `add`, `remove`, `count`, `for (id, s) in &flock`, nothing added is visited. The node's image grows by reading the two kinds. Cost follows the living, not N.

**2 Time.** All five points of the paper, yes: each `wait` ends the tick; starting again starts over, a script that starts or stops itself is refused; `left` is public; locals kept over a `wait` declare their type; a wait's key is its text without numbers and its count, and the author is told
of a script that stops by an edit. A start marks, and the first part runs after the tick's block. `seconds` by a hidden number that the world fills. And two things for the gallery:
- One script for each member of a population or an array (two lifts, four fighters, every flower) is the second step, not a far one: the record in the member's struct, as the paper says. Choose the form now, so that the first step does not stand in its way.
- **A deadline, not a countdown.** The old engine counted down each tick and had to replace it: thousands that wait would write, hash and send something in every tick. A script keeps the value of its clock at which it is due; `left` is worked out from it. The clock is the world's tick, and later one that the author names, a
  field that runs at its own pace: so the time field and the hit that slows two fighters need nothing else.
- A group of state that is given its start values stops its scripts, empties its populations and voids their names (a new match).

**3 Facts.** Facts are data, `ResultEnd` goes. `where` with a name and `in` is a clause for types, any other a fact in a `where` of its own. The layout format changes for structs with facts: a migration that breaks one gives the members that it names their start values, the node counts them, and `puckc run` says so. Fixed-point
relations second, but in this push: `Box(least <= greatest)` is what authors write first. Two parameters that do not overlap (`apart(a, b)`) as a fact, for (5): third, if it falls out.

**4 Behaviour.** C of the paper: by value, handed back, made in PIR once after linking. No `return`, `break` or `continue` out of a block, no views among a behaviour's parameters at first. `Neighborhoods.nearest` with a block, and `Sorts.order`. Shaders from the start, since distances by a scene are
what the gallery draws.

**5 Lanes, 6 Cores.** `Apart.Free(Sums, Unless, Writes, Leaves)` or `Not(Because, Why)`; a sum names what it runs through, a pair to compare carries start, step and length for each side. `Apart` first. For (6), after loops: instances of a world that touch nothing of each other (twelve hosted consoles) are free as a whole.

**7 Ends.** As the paper, which was right against the page: both ends are made on every save, side by side, for that costs nothing that can be measured (23.8 ms for 24.6), and a hash and a save that moves to another machine need both. One image where the bytes are equal. Folds at both ends until a machine shows otherwise. No tuning table. The bits of the
upper end are fixed now, with IFMA: it multiplies eight lanes of 52 bits exactly, which is where `fixed64` products, the largest part of Night Shift's tick, may one day find their lanes. For the others: a width that `Tier` gives, 32 or 64 bytes; the same exports and imports in the same order at both ends.

**8 The card.** As the paper, with one name changed: `latest(x)` for the value as it is stored, beside `shown(x)`, which blends. `compute(n)` with a `kernel(i: element_index)` that returns the element; a later pass reads `name[i]`. First the arithmetic, landed alone; then the pass. No way back into state now; the paper says what
that would need. What it is for is less a game's logic than light, distance and water: say what a grid of two and three dimensions would need, and do not close the door.

**9 Why.** As the paper. The three questions first, then `--against`. A tick that took an answer from another world names the world and the tick.

**10 The compiler in Puck.** `Words`, `Grammar`, `Form`, in this order, each compared with the C# by the lead.

**11 Any type.** As [the paper](things-paper.md): PIR with an open type, closed after linking and before behaviour, so one road serves both; the word is `any`; one parameter at first in the language, a list in PIR from the start; a body moves, keeps, hands on and compares with `==`. Code 18 is `T`, 19 a struct with its argument. Added:
- A version is known by the layout of its types and by its rule, not by the types' names: `Card` and `Coin` of two `u8` share one copy, which answers the paper's worry about the budget for code.
- `Sorts.order` says on its first line what it costs at the most and that equals keep their order. If long views need room, the caller hands it over; nothing quadratic is hidden.
- A struct that holds an array cannot be a `T`, since it stays in place. The armies of a strategy game will hold some, so `place` and its like want a rule over `&T` one day: written down, not built.
- Shaders get it with behaviour, since both are closed before SPIR-V is made: one example there.

**Merging:** 3, 1, 2, 4, 11, 5, 7, 8, 9, 10, 6. `Types.cs` gets one case from 1 (population and its name), one member from 3 (`Record.Facts`), one case from 4 (`Behaviour`); `Interface.cs` is 3's: its type codes 1 to 14 are in use, so 1 takes 15 and 16, 4 takes 17, 11 takes 18 and 19, and 3 a flag.
