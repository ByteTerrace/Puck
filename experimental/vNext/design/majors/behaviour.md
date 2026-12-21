# Behaviour handed to a function

**This page ends** when it stands in [`spec/lang.md`](../../spec/lang.md).

"Sort by my rule" and "for each pair that touches, do this" cannot be offered by a library today, so std hands out buffers instead.

```puck
export fn sort(items: &[T], before: fn(a: T, b: T) -> bool) { ... }
Sorts.sort(items = &cards, before = (a, b) { a.rank < b.rank })
Neighborhoods.pairs(among = swarm, within = 0.7, each = (i, j, near) { push(i = i, j = j, by = near) })
```

**What it means**
- A parameter can have the type `fn(...)`. The argument is the name of a function, or a block with names for the parameters. The block may read and write what is in scope where it stands, as the body of a loop there could.
- It exists while compiling only. Each call makes a version of the function with the behaviour in it, as types and lanes make versions now; there is no address of a function, nothing to store, nothing to call through. So it works in shaders,
  the inliner sees through it, and what it costs is what the loop by hand costs. Prove the last by the images.
- It cannot leave: no field, no result, no array holds one.

**Take care of:** `return`, `break` and `continue` inside a block (say what they mean, and refuse what would surprise); what the checker knows of the caller's variables after a call that ran a block any number of times; two arguments that write the same thing; ranges of the
parameters, which come from the callee; recursion; the name of the version in messages and prices.

**Measure:** `Sorts` with a rule, and one walk of `Neighborhoods` or `Crowds` that needs no buffer from its caller, used in Night Shift.

**One judge for three states** (the lead's question: strategy and chess judge a move on the real state, on what a side remembers, and on a trial). Both ways can be said now; small programs with each check and pass their examples. With a block, the rules ask `at(cell)`, and each caller says where that looks:

```puck
fn right(m: Move, side: u32 in 1..=2, at: fn(cell: u32 in 0..cells) -> u8 in 0..=4) -> bool {
  if not goes(m = m, side = side, at = at) { return false }
  let moved = at(cell = m.from)
  return not checked(side = side, at = (cell) { if cell == m.to then moved else if cell == m.from then 0 else at(cell = cell) })
}

let holds = right(m = m, side = side, at = (cell) { real.on[cell] })
let hope = right(m = m, side = side, at = (cell) { known[side - 1].board.on[cell] })
```

The trial is the last block of `right`: the same board with two cells changed, and no copy. With a copy, the boards are structs in state and the judge takes `&Board`: `&now`, `&known[1]`, or for a trial that changes much `let copy = stack([Board; 1])`, `copy[0] = b`, and the real `play(b = &copy[0])`. What is missing:
- **The obvious line for a copy, `stack(Board)`, counts as node code** ("it takes the address of a buffer", E002), so a tick may not call it. The array of one may.
- **The module's own `State` cannot be copied outside tests** (`stack(State)` is T026), so what is to be tried must stand in a struct of its own from the start.
- **A judge that asks several things by blocks** (what stands there, who owns it, what it costs) hands each on through every function. A named bundle of behaviours would end that.
- **Code size:** each block gives a copy of the rules; `&Board` gives one for all three.

## What is missing, and what is too strict

Each with its smallest example. Nothing here gives a wrong answer; what did is mended.

**Too strict**
- **A block that writes, in a `return`:** `return any(n = n, test = (i) { x = i i > 3 })` is refused (`T036`), though nothing reads `x` afterwards. Bind it first: `let r = any(...)`.
- **A counter in a block:** `each(count = n, do = (i) { all += i })` is refused, since the type does not say how often the block runs. `do: fn(i: u32) bound n` could.
- **A function with a `where` by its name:** `twice(v = n, by = less)` with `fn less(v: u32) -> u32 where v > 0`. The type of a behaviour would have to say facts: `by: fn(v: u32) -> u32 where v > 0`.
- **A generic function by its name:** `apply(v = 2u32, by = Kit.more)` with `fn more(v: T) -> T where T in whole`. A block works.
- **`positional fn at(n: u32, do: fn(i: u32))`** can be called only with a function's name, as in `at(3, act)`: a block needs `do =` before it.
- **A view or a struct with an array for a block:** `fn(row: [u32])`. Give the index and read in the block.
- **`draw` in a block** counts what the block is given as a loop's counter. Two loops over one source are refused as they are by hand; a function that gives one number twice is not seen.

**Missing**
- **A block that ends early:** `do = (i) { if i == 3 { return } ... }`. Today an `if` around the rest, or a behaviour that gives a `bool`.
- **`puckc ask Sorts.order`** says 0 ns, and records of worlds say nothing of functions that take behaviour: each caller has its own version. Its time stands in its `usual` line and in each caller's.
- **The longest time of Night Shift's tick** went from 16 ms to more than an hour in the estimate, because the constant `kept = 8` reaches `query` through one call more, on the stack, where `Cost` does not follow it. The usual time is 0.7 % up.
- **`Flocks.step`** still fills a buffer by `query`; with `nearest` one buffer goes.
- **A bundle of behaviours**, for a judge that asks several things.

