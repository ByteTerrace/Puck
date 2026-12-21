# Weaving

A function's speed alone is half the story. The other half is how small functions weave together in a loop: inlining,
registers held across calls, carry chains, and independent work side by side. This corpus ports old-engine code into
std, exactly, and prices each function alone and woven into its loop. It is the yardstick for the allocator rework,
the per-function proof checker and the agent skill.

## How it is measured

`puckc prices --weave [--upper] [Module...]` prices every `usual` block twice on the same cases, for the low end on
Zen 2 (the Steam Deck), or with `--upper` for the upper end on Zen 4:

- **woven**, as the board compiles it;
- **alone**, with every call the block reaches kept a call (the inliner's `keep`, which recording builds use), so each
  function runs as its own body, called.

The gap between them, and alone divided by woven, is the weaving score. Constants written in the block's call still
specialize the callee in both, so the score isolates inlining and what the allocator does across calls. The command
runs the interpreter over each block's cases once per mode, so it takes minutes; `puckc prices` stays the board.

## The flock

[Flocks](../../src/std/flocks.puck) and [Neighborhoods](../../src/std/neighborhoods.puck) are the old engine's
`FixedFlockSteering` and `FixedSpatialNeighborhood`, answer for answer:

- `Flocks.evaluate`, `blend`, `planar`, `coincident`, `direction` and `capped` are `Evaluate`, `BlendPreference`,
  `PlanarDirection`, `CoincidentDirection`, `Normalize` and `ClampLength(1)`. They round where the old engine rounds:
  the landing at bit 45, the root of the squares times 2^32 rounded once, the dot and the axis times it each rounded
  before the difference, and the cap's lanes toward zero. Means are `i128` sums in a struct passed by value.
- `Neighborhoods.rebuild` places points by a 64-bit key of slot and cell offsets over `Sorts.by_key`; `query` samples
  the 27 cells about a place under a budget and keeps the nearest by insertion, the same set and order as the old
  engine's heap. A cell is at most 32,768 m wide so squared distances fit 64 bits; keys wider than 64 bits are refused
  where the old engine sorted a second word.
- `Flocks.step` is the old engine's flock stress: rebuild, then each agent senses, steers and moves.

**Exact.** An oracle ran the old engine's DLL on the same splitmix64 draws. Examples hold its hashes over 400 drawn
cases of each of the six steering functions, its answers for a scene, a query on the stress grid and eight points
across cells, and its stress hashes: 256 agents one step, and 64 agents four steps on a grid and all at one place, on
the ground. Three examples hold inputs found by searching the DLL for cases that tell a rounding apart: a landing that
would truncate, a short rejection whose root rounds up, and a half step in the rejected product.

**Sentences.** The speed is capped at one; on the ground every part stays in it exactly, and on a tilted plane a
direction leaves it by a few steps over its rounded rejection's length, as the old engine's does; the neighbors' order
does not matter and the observer among them counts for nothing; a coincident pair parts opposite ways; a mean lies
among what it weighs. `rebuild` places each point once, in its cell, by cell then slot, in runs; `query` keeps only
points within the radius, never the observer, in order, and with a budget of every point the nearest of all.

**Plants.** 16 of 18 in Flocks are caught. The two that pass are no mistake an answer shows: `<=` at the radius adds a
zero repulsion as `<` does, and a landing at bit 44 changes the lanes by one part in 2^44, which no answer of 40
million showed. 14 of 14 in Neighborhoods are caught.

### Scores

Nanoseconds by the price model at c1e7a4160c: the low end on Zen 2 (the Steam Deck) and the upper end on Zen 4.

| Block | Zen 2 woven | alone | alone/woven | Zen 4 woven | alone | alone/woven |
|---|---|---|---|---|---|---|
| `Flocks.add` | 3.1 | 8.3 | 2.64 | 2.3 | 5.8 | 2.55 |
| `Flocks.mean` | 30.9 | 58.0 | 1.88 | 12.7 | 18.8 | 1.48 |
| `Flocks.direction` | 76.9 | 103.4 | 1.35 | 37.5 | 47.7 | 1.27 |
| `Flocks.planar` | 152.0 | 208.9 | 1.37 | 73.1 | 93.8 | 1.28 |
| `Flocks.coincident` | 227.4 | 310.6 | 1.37 | 109.8 | 142.5 | 1.30 |
| `Flocks.capped` | 78.6 | 103.7 | 1.32 | 39.2 | 44.6 | 1.14 |
| `Flocks.blend` | 390.3 | 532.3 | 1.36 | 185.2 | 237.7 | 1.28 |
| `Flocks.evaluate` crowd, 16 neighbors | 1440.0 | 2020.0 | 1.40 | 712.3 | 957.1 | 1.34 |
| `Flocks.evaluate` huddle, 16 at one place | 3186.6 | 4281.1 | 1.34 | 1508.1 | 1998.5 | 1.33 |
| `Neighborhoods.rebuild`, 64 points | 1700.9 | 1717.7 | 1.01 | 561.9 | 637.9 | 1.14 |
| `Neighborhoods.query`, 32 looked at | 912.9 | 965.7 | 1.06 | 549.2 | 597.5 | 1.09 |
| `Flocks.agent`: query, gather, evaluate, move | 1531.4 | 1829.1 | 1.19 | 845.0 | 988.1 | 1.17 |

A 256-agent step is about rebuild over 256 points (6.5 µs on Zen 2) and 256 agents: about 400 µs on Zen 2 and 220 µs
on Zen 4 by the model. The old engine measured 590 to 770 µs a step on the desktop's Zen 4 (.NET 11, 2.2 to 2.9 µs an
agent, the machine a quarter loaded). The board's own line for `Flocks.step` charges each unknown inner loop 100 turns
and means nothing here.

What the code shows:

- **Steering weaves; sensing does not.** `evaluate` gains 1.3 to 1.4 from weaving its leaves. `query` and `rebuild`
  own `stack` buffers, so the inliner keeps them calls: their scores are their own helpers only. `evaluate` itself, at
  1,511 instructions, is past the inliner's largest callee, so `agent` calls it too.
- **The accumulators spill.** The three means are nine `i128` sums and three weights, live across the whole neighbor
  loop with its calls to `planar` and `coincident`. About 131 of the 413 instructions of one neighbor's turn are loads
  and stores of the frame, 53 of them on the loop's own line.
- **Division and roots are routines.** The separation share, a `fixed64` quotient that is never above one, calls the
  wide division routine (about 88 cycles), where the checker cannot see that its high half is below the divisor. The
  unit lanes' `u128 / u128`, whose quotient the checker bounds, use one `div` each. `isqrt` on `u128` is a routine of
  about 40 cycles, two per `planar`.

## Where the language or the compiler got in the way

Each line names the code that showed it and the smallest fix.

- **A private function takes its name from every local and parameter in the module.** `part`, `value`, `weight`,
  `plane`, `before`, `cell`, `within`, `across` and `step` (a constant beside `fn step`) each clashed. Fix: let locals
  and parameters shadow module functions, resolving calls by call syntax.
- **`let n = length(v)` loses the loop allowance for views.** `for i in 0..n` is refused (R009) where
  `for i in 0..length(v)` passes. Fix: a name bound to `length(v)` keeps that bound.
- **Inside `for i in 0..length(v)`, the checker does not know `length(v) >= 1`.** `x % n` needed `max(n, 1)` in
  `scatter`. Fix: `i < n` gives `n >= 1`.
- **A name set from the counter forgets it is no later than the counter.** `u32(k) - start` in `rebuild`'s runs needed
  a `let ... else`. Fix: keep `start <= k` for a name only ever set to an earlier counter.
- **A binary search's midpoint needs `wrap`.** `low + (high - low) / 2` in `find` is refused though `low < high`. Fix:
  `low < high` bounds `low + (high - low) / 2` by `high`.
- **The checker knows nothing of roots.** `x 2^32 / round(sqrt(S 2^32))` is at most `2^16` for a lane of `S`, and
  `x 2^16 / ceil(sqrt(S))` too; `lane` and `shortened` carry a `min` and a `clamp` that never act. Fix: facts that
  `isqrt(a) * isqrt(a) <= a` and that a root of a sum of squares is at least each lane.
- **Landing by leading zeros is not proved.** `|x| << (lzcnt(m) - 18)` for `|x| <= m` is below `2^46`; `landed` takes a
  `min` that never acts. Fix: a range rule for that shift.
- **Sums in a struct do not count.** The `Mean` sums wrap, as the old engine's do, because the counting rule follows
  names, not members of a struct passed by value. Fix: members of a `var` struct count like names.
- **One example a function, ten million steps each.** Four steps of 256 agents do not fit, so three stress hashes sit
  after `agent`, `step` and `stress` and two of them use 64 agents. Fix: several examples a function, each with its own
  budget, or `example bound n`.
- **A constant table is not a view.** `rebuild(points = stress[0..n], ...)` is refused (T011), so `usual` blocks copy
  the stress tables into buffers. Fix: `table[..]` gives a read-only view of constant data.
- **Constants cannot use `stack`.** A table of draws through a `stack(Draws)` reference is refused (A004, node code);
  `swirl` repeats splitmix64 inline. Fix: let constant evaluation use stack buffers.
- **Views cannot live in structs.** `Flocks.step` takes 20 parameters, eight of them scratch. Fix: a struct of views
  passed by reference for the length of a call, a workspace.
- **A reference parameter passes on as `&d`.** `draw(d = d)` with `d: &Draws` is refused (T001). Fix: take `d` where a
  reference is expected and `d` already is one.
- **A vector of `unit64` does not convert to `fixed64`.** `fixed64x3(unit_vector(v))` is refused for three lanes;
  `unit_vector(v) * 1` works. Fix: a conversion of a vector of the same lanes.
- **Shift counts must match the operand's type.** `i128(x) << up` with `up: u64` is refused. Fix: any unsigned count.
- **Porting rounding is easy to get wrong.** `v - axis * along` rounds once; the old engine rounds the product first.
  Only a tie found in the DLL catches the difference. Fix: say in the arithmetic spec that a port binds each rounded
  product with a typed `let`.
- **`puckc check` and `front/examples` prove differently.** `written + 1` after `u64(written) < length(kept)` passes
  `puckc check` but not the law, whose modules allow longer views, and a table element `knot(i = i).position` is a
  compile-time value only until the law puts a statement before each part. `retain` saturates a count that never
  saturates; `placed_knot` names the element. Fix: one limit on view lengths, and constant evaluation that sees
  through the law's statements.
- **`every` takes structs but not views of them.** Scenes of neighbors and points are built from drawn seeds in the
  sentence. Fix: views of structs in `every`.
- **The board slows.** Every `usual` block runs 1,000 interpreted cases. The stress grid's blocks take `puckc prices`
  from about 15 s to about 48 s (`agent` 15 s, `rebuild` 5 s at 64 points, `query` 4 s), and `--weave` runs them four
  times. Fix: measure each block once and cost it per core, and stop a block's cases at a step budget, at least 100.

Two defects of the usual price were found here and fixed, each with a line of `front/usual`:

- A loop's exit took its share, so a loop turned sixteen times kept the walk on its back edge every turn and nothing
  after it was priced: `evaluate` over 16 neighbors priced 188 ns, less than with none. A jump out of a loop now takes
  no share.
- A loop no case reached turned to the limit of its view, on a way the walk takes where no share decides it:
  `rebuild` priced 16 s through `Sorts.by_key`'s unreached radix sort. Such a loop now turns once.

## Next

The XPBD net, then the Game Boy CPU once `match` lowers to jump tables.
