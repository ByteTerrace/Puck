# State transforms

An ordinary effect changes one cell. A **state transform** is one effect that
makes a structured change whose parts must agree: moving tokens between piles,
reordering a pile, or rewriting a board. This article describes every transform,
how it resolves and applies, and how it behaves inside a rule's firing. It's for
world authors writing `transform` statements and for host developers who apply
transforms from C#.

## One implementation for every caller

Here's a rule that deals three cards from `deck` to `hand` and then sorts the
hand by suit and rank:

```puck
rule dealThree {
  when count(deck) >= 3
  mode: Edge
  deal 3 deck to hand
  transform sort(row: hand, by: [{ row: cardSuit } { row: cardRank, descending: true }])
}
```

This fragment assumes a token-domain row `cards`, two ordered piles `deck` and
`hand` over it with an authored `capacity(4)`, and two Int attribute rows
`cardSuit` and `cardRank` declared with `domain: keysOf(row: cards)`.

Each transform is a case of `StateTransform`, and each case is implemented
once. A rule firing, a search judge, the console, and a host command all reach
that implementation by the same path:

```mermaid
flowchart LR
    Authored["StateTransform (authored)"] --> Resolve["RuleCompiler.TryResolveTransform"]
    Resolve --> Resolved["ArenaTransform (ordinals and interned keys)"]
    Resolved --> Apply["ArenaTransforms.TryApply"]
    Apply --> Arena["StateArena, inside the caller's scope"]
    Callers["Rule firing, search judge, console, host command"] --> Apply
```

`RuleCompiler.TryResolveTransform` resolves every row, key, board cell,
direction, pattern, and admitted value once, so no name is read while the
transform runs. The result is an `ArenaTransform`. `ArenaTransforms.TryApply`
runs the kernel for that case against an `ArenaTransformContext` (the arena, the
clocks, and the draw context). A rule's `transformState` effect compiles through
the same resolution; the parts a firing resolves fresh (a dynamic key, a live
zone end, a bound pool token) travel beside it in an `ArenaTransformBinding`.

A host that runs rules serves `IArenaTransformHost` so that `transformState` can
fire. `ArenaEffectHost` implements it by calling `ArenaTransforms.TryApply`.
When the host doesn't implement it, the evaluator refuses every transform as
`RuleEffectRefusal.MutationRejected` with the detail "this host applies no state
transform", and the firing rewinds.

### Apply a transform from C#

This fragment assumes a compiled `RuleCompileContext` named `context`, the
`StateArena` it describes, and an `ArenaEffectHost` named `host` over it. The
state declares a pile `deck` and a redrawable Int draw site `shuffleStream`.

```csharp
if (!RuleCompiler.TryResolveTransform(
        transform: new StateTransform.Shuffle(Row: "deck", Draw: "shuffleStream"),
        context: context,
        resolved: out var shuffle,
        reason: out var reason))
{
    Console.WriteLine(reason);
    return;
}

var mark = arena.BeginScope();

if (host.TryTransform(
        transform: shuffle,
        binding: ArenaTransformBinding.None,
        moved: out var moved,
        refusal: out var refusal))
{
    arena.Commit(mark: mark);
}
else
{
    arena.Rewind(mark: mark);
    Console.WriteLine($"{refusal.Code}: {refusal.Reason}");
}
```

### Join the caller's journal scope

A transform writes inside whatever journal scope its caller has open. The scalar
kernels open no scope of their own. When one refuses, it may already have written
part of its change, and the caller's rewind removes it. Inside a rule, that
caller is the firing, so a refused transform rewinds the whole firing like any
other refused effect (or only its savepoint, inside a `transaction`). A random
selection advances its draw site's cursor through the same scope, so the draw is
consumed only when the scope commits.

A transform is priced when it compiles, from the rows it addresses and nothing
else in the document. The price is a fixed door of 512 units plus what the
kernel does at its widest operand: the scratch it leases, the cells it visits,
the pattern steps it takes, and the journal entries its writes record,
including every board derived from a row it writes. A sort grows with the
square of its row's capacity, a board transform with the topology's cells, a
`pushRay` with its board and its pool. A random `transfer` or a `shuffle` seeks
its draw site once and then pays for every raw word attempted, including rejections (a keyed word on
a secret site); the full 64-word attempt budget is priced for each selection. The site's seed is folded when the host is built, so neither the
instance identity nor the site's name enters the price. Author a `capacity` on piles and
tables you sort or shuffle so the price reflects the row you mean. [Rule
analysis, scheduling, and work budgets](analysis.md) explains the budget.

## The scalar transforms

There are thirteen authored scalar transforms. `sort` resolves to one of two
kernels, so the arena applies fourteen. Appending to a history ring is not a
transform: it's the `pushState` effect, spelled `push row = value` (see
[Rules and firing](rules.md)).

| Transform | `.puck` spelling | Use it to |
|---|---|---|
| `transfer` | `transform transfer(…)`, `draw a to b`, `deal n a to b` | Move tokens between ordered piles, keeping their identity. |
| `shuffle` | `shuffle row with site` | Reorder a keyed row or ordered pile randomly, from a stream draw. |
| `sort` | `transform sort(row:, by:)` | Reorder stably by numeric keys. |
| `arrange` | `transform arrange(row:, from:, fromKey:)` | Reorder a pile into the arrangement a rank names. |
| `copyRow` | `transform copyRow(row:, from:)` | Write every cell of a keyed numeric row into the same key of another row of its kind, in one firing: a snapshot or restore of a whole row (chess keeps every piece's square before a move this way) without a binding per cell. |
| `components` | `transform components(members:, from:, to:, labels:, …)` | Publish the connected components of a graph keyed rows hold, each member's component and each component's sums, doing only the work its rows' changes call for. |
| `writeSet` | `transform writeSet(…)` | Write one value into the board cells a 64-bit mask or a declared set selects. |
| `boardCombine` | `transform boardCombine(…)` | Rewrite a board from set operations over boards and declared sets. |
| `boardDistance` | `transform boardDistance(row:, cost:, goals:, …)` | Write every cell's cheapest path cost to the nearest goal: a flow field, an influence map or a nearest-goal field. |
| `boardHops` | `transform boardHops(row:, board:, from:, …)` | Write every cell's fewest hops from one source: every destination a chain of jumps reaches, as halma, Sternhalma or a checkers jump chain moves. |
| `setRay` | `transform setRay(…)` | Write over the longest run a pattern accepts along a ray. |
| `clearEnclosed` | `transform clearEnclosed(…)` | Clear groups of cells with no liberty in the boundary range. |
| `pushRay` | `transform pushRay(…)` | Move a pool token and the tokens ahead of it one cell. |
| `observe` | `transform observe(row:)` | Refresh a knowledge row from what is visible. |

## Move tokens with transfer

A **transfer** moves tokens from one ordered pile to another over the same token
domain. The tokens keep their keys, so a card is the same card wherever it goes.

```puck
rule dealRandom {
  when count(deck) > 0
  mode: Edge
  transform transfer(from: deck, to: hand, selector: Random, draw: shuffleStream)
}

rule playPicked {
  when coins > 0
  mode: Edge
  transform transfer(from: hand, to: deck, selector: Key, key: cell(picked, card), insertFirst: true)
}
```

The `selector` (a `ZoneSelector`) chooses the tokens:

| Selector | Takes | Arguments |
|---|---|---|
| `First` | The first token. `draw a to b` and `deal n a to b` are this selector. | none |
| `Last` | The last token. | none |
| `Key` | The token with a given key. | `key` |
| `Slice` | The keyed token and every token after it, as one run in order. A solitaire column hands over its run this way. | `key` |
| `Random` | A token chosen by a draw. | `draw`: a redrawable Int `StreamDraw` site |

- `count` moves 1 to 4,096 tokens in one transfer, each selected afresh from
  what remains. `Key` and `Slice` move one selection, so their count is 1.
  The count may be a value the rule computes, such as a cell, a local or an
  expression (`deal want from deck to hand`, `count: more - 1`): the firing
  reads it as a whole number and refuses it as it would a literal out of range
  or larger than the source holds, and the transfer is priced as moving the
  source's whole capacity.
- A literal `key` must name a token when the source's token domain is full (its
  seeded cells fill its capacity, so it never gains a key): the world refuses
  to compile otherwise, since the transfer could only be refused when it runs.
- `insertFirst: true` puts the tokens at the head of the destination instead of
  the tail. A slice keeps its order either way.
- A transfer onto its own pile is a reorder: the token moves to the chosen end
  and every other token keeps its relative order. A slice onto its own pile with
  `insertFirst` rotates the run to the front; without it, nothing moves.
- A random transfer selects each token with the shared unbiased bounded sampler,
  rejecting raw words until an index in the remaining count is accepted. After the last token, the site's
  own cell records the last sample.
- `from` and `to` may be live zones (`$zones[…]`), and `key` may be a dynamic
  key such as `cell(picked, card)` or `zone(hand, first)`. Both resolve when the
  firing reaches the transfer.

A transfer refuses when its ends aren't two ordered piles over one token domain
or a live end selects no row (`TransferEndsMismatched`), when its selector
arguments or count don't match (`TransferSelectorArguments`), when the source
holds too few tokens (`TransferSourceShort`), when the destination has no room
(`TransferDestinationFull`), when the source doesn't hold the selected token
(`TransferTokenAbsent`), when the arena refuses the member move
(`TransferRejected`), or when the draw site isn't usable (`TransferDrawSite`).

## Reorder with shuffle, sort, and arrange

A reorder addresses a row whose order is its own: a keyed row or an ordered
pile. A board's positions are topology cells and a ring's positions are slots,
so naming either is refused where the transform is authored. Every reorder
reaches the arena as one permutation.

### shuffle

```puck
rule shuffleDeck {
  mode: Edge
  shuffle deck with shuffleStream
}
```

`shuffle` reorders a keyed row or ordered pile using a redrawable Int
`StreamDraw` site. Its draw mode chooses which permutation guarantee you get:

- **Uniform Fisher-Yates (`mode: WithReplacement`, the default):** runs one
  Fisher-Yates pass walking down from the last position and swapping with an
  unbiased pick from `[0, i]` via the shared Maths rejection sampler. Every one
  of the *n*! permutations is equally likely. A row of *n* members makes *n* − 1
  selections and consumes every accepted and rejected raw word (at most 64 words
  per selection). **Use this whenever fairness requires a true uniform
  permutation** (competitive card games, poker, solitaire, casino shoes where
  every ordering must be equally probable and unpredictable).
- **Spread dealer shuffle (`mode: Stratified` or `mode: LowDiscrepancy`):**
  advances the site's cursor by 1 and produces a deterministic bijection with
  guaranteed positional spread rather than uniform probability over all *n*!
  orders. `Stratified` places elements via `StratifiedShuffle.Permute` (so an
  ordered deck of 4 suits distributes one card of each suit into every quarter),
  and `LowDiscrepancy` orders elements by `LowDiscrepancy.R1` keys (breaking
  clusters without dyadic power-of-two alignment). **Use this when an author
  wants anti-clumping or guaranteed pacing** (encounter decks, loot bags, music
  or event playlists, or curated dealer deals that avoid long streaks of one
  suit or kind) — never when competitive uniform-permutation odds are required.

In both modes, persisting the site's cursor reproduces the exact permutation, a
row with fewer than two members consumes nothing, a budget or source refusal
rewinds through the caller's scope, the site's cell records the last sample, and
the shuffle reports movement even when the permutation is the identity.

### sort

`sort` orders a row stably by the numeric keys in `by`, each with its own
direction. Ties keep their original order. It has two forms, and the compiler
picks the kernel from the form:

| Form | Example | Kernel |
|---|---|---|
| Own values | `transform sort(row: scores, by: [{ row: scores, descending: true }])` | `SortKeyed`: the sole key is the target, which must be a keyed or ordered `Int` or `Fixed` row. |
| Attributes | `transform sort(row: hand, by: [{ row: cardSuit } { row: cardRank, descending: true }])` | `SortZone`: the target is an ordered pile and every key is a distinct numeric row keyed over a token domain. |

In the attribute form, the first key decides and later keys break ties. Each
token's value is read from an attribute row by the token's key, so an attribute
keyed over another domain whose keys name the pile's tokens sorts it as one over
its own domain does: one deck's `cardSuit` orders the piles of every table's own
deck. A token that an attribute row doesn't carry sorts as zero under that key.
The attribute form's target may be a family member the binding selects
(`sort(row: pass[$each], …)`), as a shuffle's may. An own-value key must stand
alone, on a named row. Both forms sort by each cell's live value at the firing's
tick, so a key cell that advances or cycles sorts by what a rule condition would
read from it then, not by its stored base.

### arrange

`arrange` reorders an ordered pile of at most 20 tokens into the arrangement at
a Lehmer rank read from an `Int` cell. It's the inverse of
`$reduce:arrangementRank`: rank 0 is the token domain's own order, and a rank at
or beyond *k*! (for *k* tokens) refuses. Every token in the pile must be
declared by its domain.

```puck
rule arrangeHand {
  mode: Edge
  transform arrange(row: hand, from: game, fromKey: arrangement)
}
```

The rank cell is the row's slot cell, or a literal key of a keyed row. The
packed permutation functions in expressions have their own 16-element limit; see
[Reads and expressions](expressions.md).

### shuffle versus arrange

Both permute a pile, and they aren't interchangeable. `shuffle` consumes draws
and advances a site's cursor, and it works on any keyed row or ordered pile of
any size. `arrange` is deterministic: the same rank always gives the same order,
it consumes nothing, and it stops at 20 tokens.

## Solve finite compatibility constraints

Three relays share a site. Any two that can hear each other must use
different channels. A rule can assign all three without knowing the
channels in advance:

```puck
rule "assign-relay-frequencies" {
  when requested == 1
  transform solveFinite(
    budget: 40,
    variables: [
      { into: north, domain: 7, from: northAllowed },
      { into: east, domain: 7 },
      { into: south, domain: 7 }
    ],
    relations: [
      { left: 0, right: 1, allowed: [6, 5, 3] },
      { left: 1, right: 2, allowed: [6, 5, 3] },
      { left: 2, right: 0, allowed: [6, 5, 3] }
    ]
  )
  requested = 0
}
```

Each `into` names a different integer state slot. Bit *n* of `domain` admits
value *n*, so mask `7` admits channels 0, 1, and 2. An optional `from` reads
an integer mask from a separate slot and intersects it with the declared
domain. Setting `northAllowed` to `2` therefore pins the north relay to
channel 1. The relation endpoints index the variable list. For each left
value, its entry in `allowed` gives the right values it accepts. For example,
`allowed[0] = 6` permits channels 1 and 2, but not 0.

The solver narrows the domains and tries choices in a deterministic order.
It returns the first feasible assignment, not an optimum. The firing checks
the finished assignment again before publishing it. If the problem is
infeasible or the budget expires without a verdict, the firing refuses and
leaves the previous channels and `requested` unchanged. The two refusals are
distinct: exhaustion does not prove impossibility. See
`StateTransform.SolveFinite`, `FiniteUnknown`, and `FiniteRelation` for the
model, and `FiniteConstraintPlan.Solve` for the work units.

### Record a refusal instead of refusing the firing

A refused firing rewinds whole, so a rule that wants to show why a solve found
nothing needs a second rule behind the same gate. Give any `solveFinite` model a
`refusal` integer slot instead: the solver then records its verdict there and the
firing carries on, so one rule branches on it.

```puck
rule "assign-relay-frequencies" {
  when requested == 1
  transform solveFinite(
    budget: 40,
    variables: [
      { into: north, domain: 7, from: northAllowed },
      { into: east, domain: 7 },
      { into: south, domain: 7 }
    ],
    relations: [
      { left: 0, right: 1, allowed: [6, 5, 3] },
      { left: 1, right: 2, allowed: [6, 5, 3] },
      { left: 2, right: 0, allowed: [6, 5, 3] }
    ],
    refusal: verdict
  )
  if verdict == 0 {
    status = "ASSIGNED"
  } else {
    status = "NO ASSIGNMENT"
  }
  requested = 0
}
```

The slot reads 0 when the solver answered (and published its answer), 1 when it
proved that no legal answer exists, or, for a `checkOnly` model, that the
checked choice is illegal, and 2 when the work budget ran out before it could
say. The previous answer and every other output slot stand unless the solve
answered. A verdict is a statement about the problem. A state fault (an absent
mask or capacity, a proposal that fails verification, a destination that does
not keep a value) still refuses the firing, because no verdict about the problem
can be recorded then. The slot is an ordinary integer slot that admits 0 through
2, named by nothing else in the solve.

### Count every answer

A compatibility solve (relations, no `assignment` or `knapsack`) can also count
every answer it admits. Give it `count: { into: n, budget: 1024, exact: done }`.
After a solve that answers, the search runs again under its own budget, and
instead of stopping at the first answer it counts each one and goes on.
Propagation removes no answer, so the count is exact when the search finishes
(`exact` reads 1). When the budget runs out first, `into` holds how many it
found, a lower bound, and `exact` reads 0. A solve that finds no answer records
only its verdict, and the previous count stands. Counting can cost
exponentially more than finding one answer, which is why it has a budget of its
own. The [seating lab](../../../worlds/debug/labs/seating.puck) reports its
count.

### Find or check a minimum-cost assignment

Use `assignment` with an empty `relations` list when each variable (a source)
must take a distinct target, its domain is fixed, and the goal is to minimize
the sum of its target costs. Give it one cost vector per source and an
`openTargets` slot whose bits say which targets are available. The compiler
selects weighted matching for this shape and rejects relations between two
selected targets. Set `checkOnly: true` to check the current choices without
optimizing them or writing outputs.

For repair, give the solver a text `checkpoint` slot with `ruleOwned: true`.
World compilation rejects an unprotected checkpoint. A single
closed target uses the saved matching; broad edits and openings solve from
scratch. An optional `work` integer slot records counted solver
operations on success. The work count is not elapsed time and excludes
decoding, verification and arena publication. An optional `optimum` integer
slot records the least total cost, which a repair and a cold solve of one mask
always agree on whichever equally good targets they place. Both slots must
admit every value the solver can store: `work` 0 through the budget, `optimum`
the cheapest through the dearest total the cost matrix allows. If the target mask changes
but the solve refuses, the previous choices are still in the arena;
keep a separate applied-mask slot if readers need to know they are stale.

Two optional slots deal with equally good assignments. `alternatives` receives
1 when another assignment reaches the same least cost and 0 when the published
one is the only one. `variant` is an input that steps to another: the solver's
answer is turned that many times, each turn moving the matching along a cycle
or path of edges the certificate proves tight, so every turn keeps the least
cost. Turn `k` searches from source `k` (modulo the source count) onward, so
successive turns move different sources. The turns are a fixed sequence, not
a ranking: they can come back round before visiting every equally good
assignment, and an answer with no equal is unchanged by any `variant`.
Counting the equally good assignments would mean counting perfect matchings,
which the solver does not do. The checkpoint keeps the solver's own answer and
the turns share the solve's budget, so a changed `variant` costs turns, not a
fresh solve. See the [formation lab](../../../worlds/debug/labs/formation.puck)
for the rule pattern and `formation.twins.variant` for the turns.

### Choose one item per group under a shared capacity

Use `knapsack` (the multiple-choice knapsack) with an empty `relations` list when each variable chooses one
item from its own group. Give the plan aligned `weights` and `values`
vectors, plus the live integer `capacity` slot. Reusing an ordinal across
different groups is allowed. The solver maximizes total value and chooses
the lexicographically smallest item sequence on ties. Set
`checkOnly: true` to test a manual choice against the same rules.

Three optional slots read and report the ties. `optimum` receives the greatest
total value. `ties` receives how many different choices reach it (clamped at
the largest integer, and at least 1 after an answer). `variant` is an input: it
names which of those choices the solve reads back, counted from 0 in item order
and taken modulo the tie count, so 0 is the default smallest and any seeded draw
selects one of the equally good choices. The count and the read-back come from
the one table the solver already fills, which carries the number of choices
beside each best value.

This plan allows capacities from 0 through 1024 and uses bounded integer
dynamic programming. It solves anew each time, without any retained
certificate. A caller with too little work budget gets a work refusal
rather than an infeasibility verdict. See the
[loadout lab](../../../worlds/debug/labs/loadout.puck) for a complete rule.

## Rewrite a board

These transforms write a board row: a row over a topology's cells. The cell and
board model is in [Topologies and boards](topologies.md).

### writeSet

`writeSet` writes one value into every board cell whose bit is set in a mask
read from an `Int` cell. It serves a board of at most 64 cells, because a mask is
one 64-bit expression value. A bit past the topology's cell count is skipped.

```puck
rule paintMask {
  mode: Edge
  transform writeSet(row: highlight, set: game, setKey: mask, value: 1)
}
```

`setKey` is the mask's cell: omit it for a slot row, give a literal key for a
keyed row, or give a dynamic key. The value must be one the board admits, and a
`Bool` board takes only 0 or 1.

`set` can also name a declared cell set instead of an `Int` row. Then
`writeSet` writes the value into each of the set's members on a board of any
size, leaves every other cell unchanged, and takes no `setKey`. [Read a declared
set](topologies.md#read-a-declared-set) covers the rules.

### boardCombine

`boardCombine` rewrites a board from one or two sources over the same
topology in one mutation. It's the tool for boards wider than a 64-bit mask. A
source is a board row or a declared cell set, named in `left` or `right`. The
sources are read from their value planes as cell sets and combined a word at a
time, so a 19×19 board's `Or` is six word operations, and the result lands
through one set write for its members and one for the rest
(`StateArena.TryWriteBoardCells`), which writes, journals and wakes readers only
for the cells whose value changes.

```puck
rule copyBoard {
  mode: Edge
  transform boardCombine(row: highlight, operation: Copy, left: board)
}
```

| Operation | Needs | Result |
|---|---|---|
| `Copy` | `left` | Every cell of `left`, value for value, including its empty value. |
| `Fill`, `Clear` | nothing | Every cell a member, or no cell a member. |
| `And`, `Or`, `Xor`, `AndNot` | `left`, `right` | Membership algebra over the two boards. |
| `Not` | `left` | Every cell that isn't a member of `left`. |
| `Shift` | `left`, `direction` | Each member moved one step along the direction; a member with no neighbor that way drops. |
| `Image` | `left`, `element` | Each member carried through a point-group element. |
| `Reach` | `left`, `right` | The members of `left` and every member of `right` a path of members of `right` joins to one: a flood fill from `left` through `right`, finished in the one firing. |

`Reach` replaces a flood that grows one step a tick. Go's area scoring floods
each side's reach from its stones through the empty points in one rule:

```puck
set goOpen: board(goBoard, 0..0)
set goBlacks: board(goBoard, 1..1)

rule "go-score" {
  when goOver == 1 and goScored == 0
  mode: Level
  transform boardCombine(row: goBlackReach, operation: Reach, left: goBlacks, right: goOpen)
}
```

The flood dilates its newest cells a word at a time while there are enough of
them that a word step costs no more than visiting each, then visits the rest
cell by cell, so one firing costs at most a visit of every cell
(`CompiledTopology.Reach`, priced by `CompiledTopology.ReachWork`).

Except for `Copy`, a cell is a **member** when its value differs from its
board's empty value; the result writes `value` (default 1) to members and the
board's empty value elsewhere. No values are added together; the operations
work on membership only. `value` can't be the target's empty value. A declared
set reads like a board holding `value` at its members and the target's empty
value everywhere else, so `Copy` paints the set; see [Read a declared
set](topologies.md#read-a-declared-set).
[Topologies and boards](topologies.md) covers membership and point-group
elements.

### boardDistance

`boardDistance` writes into an `Int` board every cell's cheapest path cost to
the nearest of a set of goal cells, in one firing. It's the whole-board form of
the `pathCost` query: where `board(pathCost, …)` answers one origin and one
target, one `boardDistance` firing answers every origin at once. A strategy
game keeps one field per order and lets every unit read its own cell and step
downhill, instead of running one search per unit per step. The same field
serves an influence map or any "how far to the nearest X" question.

```puck
rule "march" {
  mode: Level
  transform boardDistance(row: field, cost: terrain, goals: rally, limit: 4000, unreached: -1)
}
```

| Member | Needs | Meaning |
|---|---|---|
| `row` | required | The `Int` board written. It may be a live row (a family member the binding selects), as `boardCombine`'s `row` may. |
| `cost` | required | An `Int` board over the same lattice holding each cell's entry cost. |
| `goals` | required | A board whose members (cells whose value differs from its empty value) are the goals, or a declared cell set. A goal board may be a live row too. |
| `limit` | optional | The greatest distance written, zero or more. Absent means no limit beyond the row's own upper bound. |
| `unreached` | optional, default `-1` | What a cell reads when no goal is reachable from it within the limit. |

The cost model is `pathCost`'s, so a field and a query never disagree. A step
moves to a neighbor along any direction of the topology, a grid's diagonals
included. A path costs the sum of the `cost` values of the cells it steps onto,
and the cell it starts from costs nothing. A cell with a negative cost is never
stepped onto. Each cell's value is the least `pathCost` from it to any goal,
with the limit as `maxCost` and the whole board as the visit budget. That fixes
the edge cases:

- A goal reads 0, whatever its own cost.
- An impassable cell that isn't a goal still reads a distance, the cheapest
  step off it, so a piece standing on one can leave.
- An impassable goal is never stepped onto, so its neighbors don't reach it.
  To walk to the cells beside a blocked target, mark those cells as goals.
- With no goals, every cell reads `unreached`.

The row's declared upper bound limits the field as `limit` does: a distance the
row can't hold reads `unreached` rather than being clamped. Every row the
transform can write must admit 0 and the `unreached` value, and `unreached`
must be negative or greater than every distance written. So the default `-1`
needs a row whose bounds start at `-1` or lower, and a positive `unreached`
needs a `limit` below the row's upper bound. The compiler refuses any other
combination with `EffectKindInadmissible`.

The search is one multi-source Dijkstra run backwards from the goals
(`BoardQueries.Distances`), so each cell settles once. On a graph with one-way
edges the search follows each edge only the way it points
(`CompiledTopology.Predecessors`). Declare bounds on the cost row: when its
upper bound is at most 63 (`BoardQueries.MaxBucketCost`), the search keeps its
frontier in a bucket queue, one bucket per cost, and does a constant amount of
work per cell and per step between cells. Without bounds, or above 63, it uses
a binary heap and pays a logarithmic factor per step. The firing compares the
field with the row and writes, journals and wakes readers only for the cells
whose value changes.

Its price comes from the topology and the cost row's declared bound alone
(`BoardQueries.DistancesWork`): the scratch the frontier leases, the search's
own operations at the rate a constraint solver's are priced
(`TransformWork.SolverOperations`), the reads of the cost board and the row,
and an arena store of every cell, since a first firing writes them all. One
firing over a 48 by 48 grid with diagonals and costs bounded `-1..9` is priced
at about 45,000 units.

### boardHops

`boardHops` writes into an `Int` board every cell's fewest hops from one
source cell, in one firing. It's the whole-board form of the `jumpDistance`
query: where `board(jumpDistance, …)` answers one destination, one `boardHops`
firing answers every destination at once, so a game can light every hole a
selected piece can reach, or weigh every destination of a piece, without a
search per destination. Sternhalma's door and its computer read their hops this
way (`worlds/standard/games/sternhalma/rules.puck`).

```puck
rule "reach" {
  forEach: tables
  transform boardHops(row: reach[$member], board: marbles[$member], from: picked[$member])
}
```

| Member | Needs | Meaning |
|---|---|---|
| `row` | required | The `Int` board written. It may be a live row (a family member the binding selects). |
| `board` | required | The board read for occupancy, over the same lattice: a cell is occupied when its value differs from the board's empty value. It may be a live row too. |
| `from` | required | The source cell: a cell of the topology, or a dynamic key naming one, as `clearEnclosed`'s `from` is. |
| `unreached` | optional, default `-1` | What a cell no chain of hops reaches reads. |

The hop is `jumpDistance`'s, so a field and a query never disagree: a hop
follows one direction twice, over an occupied cell onto an empty cell beyond
it, a chain may change direction, and the source counts as vacated throughout.
The source reads 0 and every cell a chain reaches its fewest hops. A step to a
neighbour is no hop; a game that allows steps marks them itself. Every row the
transform can write must admit 0 and the `unreached` value, which must be
negative, since a hop count may run up to the row's upper bound and a count the
row can't hold reads `unreached`. The search is one breadth-first pass from the
source (`BoardJumpDistanceQuery.Hops`, which the query shares), and the firing
writes, journals and wakes readers only for the cells whose value changes. Its
price is the search's, each cell queued once and both neighbours along every
direction read from it, with the board's read and a store of every cell.

### setRay

`setRay` walks outward from an origin cell along one direction, excluding the
origin, and stops at the edge or when a wrapped topology returns to the origin.
It writes `value` over the longest prefix of that word an `Int` pattern accepts.

```puck
rule capture {
  mode: Edge
  transform setRay(row: board, from: 5, direction: E, pattern: capture, value: 1)
}
```

An empty accepted prefix refuses (`SetRayEmptyPrefix`). Write the pattern so a
run must end with the symbol that closes it, for example one or more opposing
discs followed by one of your own. A run that reaches the edge without that
symbol then accepts nothing, and the move refuses. The origin can be a literal
cell of the topology or a dynamic key. See [Patterns](patterns.md) for the
pattern language.

### clearEnclosed

`clearEnclosed` finds every group of cells whose values lie in the inclusive
range `lower..upper` beside the filled origin cell. A neighboring cell
outside the group counts as a liberty if its value is in the inclusive range
`boundaryLower..boundaryUpper`. Each boundary bound defaults to the board's
empty value. The transform writes the empty value over every group with no
liberties. Use the same ranges in `$board:enclosedAt` to predict the capture
before placing the piece. Both inspect the groups with the origin treated
as filled.

```puck
transform clearEnclosed(row: board, from: cell(moveCell, $value), lower: 2, upper: 2, boundaryLower: 0, boundaryUpper: 0)
```

The board must be an `Int` board, and the range can't contain its empty value.
The origin can be a literal cell or a dynamic key. The row can be a family member a
sweep binds, such as `goBoard[$member]`, each member a board over its own copy of one
grid, as `boardCombine`'s can. Each bound may be a value the rule computes, so one
rule clears whichever side was captured (`lower: foe, upper: foe` with
`local foe = 3 - mark`); a firing whose computed group range takes in the empty
value, or whose computed boundary range is reversed, is refused
(`ClearEnclosedRange`), and the transform is priced for the costliest ranges its
board's planes can read.

## Move pool tokens along a ray with pushRay

`pushRay` moves one live pool instance and the tokens ahead of it one topology
cell, like a block pushed down a row. It starts from an instance bound by a pool
iteration or claim:

```puck
transform pushRay(pool: pieces, cell: cell, value: kind, from: mover.cell, topology: board, direction: E, pattern: pushable, pushPattern: push, stopPattern: stop, empty: 0)
```

- `cell` is the `Int` field holding each token's topology cell, and its bounds
  must admit every cell of the topology. `value` is the `Int` field whose value
  is each token's pattern symbol.
- `from` must be the bound instance's own `cell` field.
- `pushPattern` selects occupants that join the moving run; `stopPattern`
  selects occupants that block it, even when `pushPattern` also selects them.
  Other occupants are passable and stay in place, so a destination can be
  shared.
- The first cell with no selected push occupant ends the run. The whole word
  (the mover, the pushed tokens in ascending pool-slot order within each cell,
  then the terminator's passable occupants, or `empty` for an empty cell) must
  match `pattern`.

Reaching an edge or a cycle, meeting a stop occupant, or a word the pattern
rejects refuses the move (`PushRayBlocked`), and no token moves. Pools and
bindings are covered in [Records, pools, and handles](records-and-pools.md).

## Refresh knowledge with observe

`observe` refreshes a **knowledge row**, a row that records what one side of a
hidden-information game has seen. It takes the knowledge row's name and nothing
else, because the row's `knowledge` facet already names its `source`, its
visibility `mask`, and its optional `positions` row:

```puck
transform observe(row: redKnows)
```

The transform reads the source rows, which are hidden information, so it runs
where they live; in Puck.World that is the authority. It refuses with
`ObserveBoard` when the row isn't a knowledge row, and with `ObserveSources`
when its source or mask doesn't fit the knowledge row's topology. What a refresh copies, how visibility is stamped, and how
knowledge follows a piece that moves are described in [Row and cell
behavior](traits.md#remember-what-was-seen).

## Group a graph with components

`components` keeps the connected components of a graph its rows hold. The
members are the live keys of one keyed row, each spelling a positive integer
id. A link is a key in two Int rows naming its ends (`from`, `to`), and it
joins them while both are members and, when an `active` row is named, while
its cell there is positive. The transform writes each member's label, the
least member id its component holds, into `labels` under the member's key, and
for each sum, the component's total of the members' amounts into `into` under
the label's key:

```puck
rule "power-group" {
  mode: Level
  transform components(
    members: powerPorts, from: powerFrom, to: powerTo, active: powerLive,
    labels: powerGroup,
    sums: [
      { of: powerSupply, into: powerAvailable, held: powerSupplied },
      { of: powerDemand, into: powerNeeded, held: powerDemanded }
    ],
    changed: powerChanged, revision: powerRevision
  )
}
```

A firing does the work its rows' changes call for, not a pass over the graph.
The transform follows every row it reads through the arena's change feed (an
`ArenaRowMirror` each, rewinds included), so an idle graph costs a version read
a row. A changed amount moves only its component's totals. An added link that
joins two components relabels the smaller. A removed link outside the
component's spanning forest changes nothing; one inside it probes both of the
cut's sides through the forest under a small budget, so a large component that
loses a small piece walks only that piece. Removing several links walks each
broken component once. The graph is a `DynamicComponents`
(`Puck.Abstractions.Collections`) whose tables are sized from the rows'
capacities when the transform first fires, so a firing allocates nothing.

What it writes is a function of the rows alone. Each cell is compared before it
is written, writes go in member-id order with removals first, and a member that
leaves has whatever was published under its key removed. The transform also
follows the rows it writes, so a cell a rewind, an undo or another writer moved
is written again on a later firing. A restore into a fresh arena rebuilds the
graph and writes nothing that already matches.

With `changed`, the transform sets 1 under every member whose label, held
amounts or component totals it rewrote, and under every member that left, so
rules that serve members read only those keys (`forEach: powerChanged`) and
remove each one they handle. `held` rows copy each member's amounts as the
totals beside them counted them, so a rule's share of a total reads amounts
consistent with it; every sum names one when `changed` is given. `revision`, a
Text slot, records the revision of the rules that sweep `changed`. A reload
that edits one of those rules marks every member changed once, so the edited
rule serves them all.

The compiler refuses a row that is not a plain keyed row (no traits, eviction or
pool), an Int amount row without bounds whose sum over the members row's
capacity fits an Int, an output that declares bounds or that rules don't own,
an output with less room than the members row, and two roles naming one row.
A mark that finds `changed` full (its readers have not yet taken what they
handled) is owed to a later firing, so the row needs room for the members
alone. A write an output refuses at runtime
refuses the firing with `ComponentsPublication`. The standard's utility grids
are built on it ([utility networks](../../authoring/utility-networks.md)).

## What a transform may write

A transform writes what it reads into the rows it writes: a sort's order spells
its keys, a mean spells the members its filter kept, and an arrangement spells
its rank. So the compiler refuses a transform that writes a row some reader may
see while a row it reads withholds from that reader by its declared row policy.
The refusal is `TransformWidensAudience`, and it names both rows and their
audiences. A cell's own policy is a value a state command sets or clears without
recompiling, so the compiler never judges seeded cells; the arena judges every
current cell and containing-zone policy before the kernel runs and refuses the
firing by the same name.

Each audience comes from the declarations alone
(`StateVisibility.Encloses`). A public row encloses every audience, and a
restricted row never encloses a public one. A restricted row encloses a
restricted audience when it lists every reader the audience lists and the
audience admits no live reader row other than its own `readersFrom`. The
reads come from the resolved operation, including dynamic keys, live zone
selectors, declared sets, and rows that are both read and written. Gates,
branch conditions, iteration membership and decision scores that decide whether
a transform runs are dependencies too. The check conservatively covers every
row a live selector can choose and every cell of a read row.

Before applying a transform, the arena checks the same dependencies against
current cell visibility and the restrictions of every ordered zone containing
each token. A restriction acquired after compilation therefore cannot leak
through a later sort, selection or board write, and neither can a zone
redeclared private: the arena takes the zones it checks from its own
declarations, never from a catalog reused across the redeclaration. A firing
checks the one row each live end selects rather than every candidate, and
every other row the transform or its gate reads, a member of the end's own
family included, since a gate may read another member than the one the binding
selects. A family member read by the binding's own key (`pile[$each]`) is
checked only at that binding's firing. Refusal happens before kernel
writes, and a refused rule firing rewinds its earlier effects as well. Private
transforms remain valid when every source encloses the destination audience.
`observe` retains the deliberate projection its knowledge row declares.

A rule compiles its transforms through this check, so an authored rule is
refused at validation. A submitted transform goes through the same resolution,
so it's refused when it composes, whatever grants its principal holds. An
observe grant decides whether the actor may read a row. It doesn't decide
whether the written row's audience may.

A transform never declassifies a value. When a game means to show a hidden
value, a rule writes it through its own `setState`. Word spy is an example: its
`nearest` picks the clue word into a row only the spymasters read, and the rule
that announces the clue's number copies the word into the public row. Moving
membership from a private zone to a public zone is also disclosure: compute the
result within the private audience and publish the intended result through an
explicit rule write, rather than using a transform to widen its audience.

## Dynamic keys in transforms

A transform may carry one dynamic key, compiled to `TransformStateEffect.KeyRef`
and resolved when the firing reaches the transform:

| Transform | Field that accepts a dynamic key |
|---|---|
| `transfer` | `key` |
| `setRay` | `from` |
| `clearEnclosed` | `from` |
| `writeSet` | `setKey` |

A literal is resolved once at compile time, and a dynamic key is resolved per
firing, so a rule gated on the held token can paint a board from
`legal[cell(held, token)]` after clearing it. A dynamic key that names no cell,
such as an empty pile's endpoint, refuses the transform. `arrange`'s `fromKey`
takes a literal only. A rule's `local` read by its bare name is a dynamic key,
as it is inside brackets: `key: card` over `local card = ask[$each].card` moves
the token `key: ask[$each].card` moves, and never the literal key `card`. Live zone ends
(`$zones[…]` for a transfer's `from` and `to`) resolve the same way, and their
index reads a local or a family member's cell (`$zones[ask[$each].from]`) as
`draw` does; see [Rules and firing](rules.md).

## Refusals

A scalar kernel refuses with a `TransformRefusal`, tagged under the
`state.transform` refusal catalog. The shared admission check can first refuse
`RuleRefusal.TransformWidensAudience` when current visibility restricts a read.
Each group of kernel refusals belongs to one transform:

| Transform | Refusals |
|---|---|
| any | `RowUnaddressable` |
| `transfer` | `TransferEndsMismatched`, `TransferSelectorArguments`, `TransferSourceShort`, `TransferDestinationFull`, `TransferTokenAbsent`, `TransferRejected`, `TransferDrawSite` |
| `setRay` | `SetRayAddressing`, `SetRayEmptyPrefix`, `SetRayValueInadmissible` |
| `shuffle` | `ShuffleRowShape`, `ShuffleDrawSite` |
| `sort` | `SortZoneShape`, `SortZoneAttribute`, `SortKeyedShape` |
| `writeSet` | `WriteSetBoard`, `WriteSetSource`, `WriteSetValueInadmissible` |
| `boardCombine` | `BoardCombineBoard`, `BoardCombineOperands` |
| `boardDistance` | `BoardDistanceBoard`, `BoardDistanceOperands` |
| `arrange` | `ArrangeShape`, `ArrangeRankSource`, `ArrangeRankRange` |
| `copyRow` | `CopyRowShape` |
| `components` | `ComponentsPublication` |
| `pushRay` | `PushRayBlocked`, `PushRayAddressing` |
| `clearEnclosed` | `ClearEnclosedBoard`, `ClearEnclosedOrigin`, `ClearEnclosedRange` |
| `observe` | `ObserveBoard`, `ObserveSources` |

Most shape problems are caught earlier. The compiler refuses a transform whose
rows, patterns, directions, or values can't work, reporting
`EffectKindInadmissible` and naming the transform, or `TransformWidensAudience`
for a transform that would show a row to readers it withholds from (see
[What a transform may write](#what-a-transform-may-write)). The runtime refusals above
cover what only the live state can decide, such as an empty source pile or a
full destination. Inside a rule, a runtime refusal is recorded in the
evaluator's ledger and rewinds the firing.

## Transforms in a search judge

A search judge evaluates rules against a candidate position inside a scope it
always rewinds. `ArenaSearchEffectHost`, the library's judge host, derives from
`ArenaEffectHost`, so every scalar and vector transform applies inside the
candidate's scope and rewinds with it. A draw a transform consumes rewinds too.
A custom host serves whichever transforms its own `IArenaTransformHost`
implementation handles. [Search](search.md) describes judges and what they
refuse.

## Vector transforms

Four more transforms, `mix`, `mean`, `nearest`, and `remember`, compute over
vector rows; they're described in [Vectors and embedding spaces](vectors.md).
They share the resolution path above. Each opens its own scope, nested inside
the caller's, and reports the catalogued `RuleRefusal` and `RuleEffectRefusal`
codes of `Puck.State` instead of `TransformRefusal`.

## Limitations

- **One transform, one effect.** A transform is a single effect in a firing, and
  its refusal rewinds the firing. To let a transform fail without failing the
  rule, put it in a `transaction` with an `onFailure`.
- **Bounded shapes.** A transfer moves at most 4,096 tokens, `arrange` handles at
  most 20 tokens, and `writeSet` handles boards of at most 64 cells.
- **No custom transforms.** `StateTransform` is a closed set. A document project
  extends rules with its own effect arms instead; see [Host and extend the state
  engine](hosting.md).
- **One dynamic key.** Each transform carries at most one dynamic key.

## Key types

| Type | Project | Purpose |
|---|---|---|
| `StateTransform`, `ZoneSelector`, `SortKey`, `BoardCombineOp` | `Puck.State` | The authored transform and its options. |
| `ArenaTransform`, `ArenaTransformBinding` | `Puck.State.Rules` | The resolved transform, and the parts a firing resolves fresh. |
| `ArenaTransforms`, `ArenaTransformContext` | `Puck.State.Rules` | The kernels and what they run against. |
| `IArenaTransformHost` | `Puck.State.Rules` | What a host serves so a rule's transform can fire. |
| `TransformStateEffect` | `Puck.State.Rules` | A compiled `transformState` effect. |
| `TransformRefusal` | `Puck.State.Rules` | The runtime refusals of the scalar transforms. |
| `StateTransferCapacity` | `Puck.State` | The transfer count ceiling. |

## Next steps

- [Rules and firing](rules.md): see how a transform's refusal interacts with the
  rest of a firing.
- [Generators and draw sites](generators.md): declare the stream draw a shuffle
  or random transfer consumes.
- [Topologies and boards](topologies.md): understand the boards that `writeSet`,
  `boardCombine`, `boardDistance`, `setRay`, and `clearEnclosed` rewrite.
