# What is missing

What the language lacks and a program can show is a case in [cases/missing](../cases/missing): each file there says what
is missing and what the check says of it today, and fails the day it is mended. What stands here no case shows: a check
does not say it, as it is the work of a tool, of the running node or of the machine code; no form for it exists to write;
or no case has been written for it yet.

## Without a form to write

- `wait 2 seconds` cannot use a fighter’s own clock, `fighter.time`.
- There is no fact `apart(a, b)` for disjoint views.
- A behaviour cannot specify a call limit, so `sum += i` needs its own bound.
- `by: fn(v: u32) -> u32` cannot require `v > 0`.
- A function that only reads its module's state cannot say so: there is `own: &State` and no `own: State`. So each call
  through an input counts as one that may remove members there: `for u in force.units { force.strength() u.hp }` is `E014`
  if a unit holds arrays.
- Members by owner and kind without a look at all of them. `count(of = soldiers, which = (s) { s.side == side })` costs
  what all the living cost, each time.
- All decide on one state, then it is applied: written as two loops. Nothing says that the first writes only what it decides.
- An array with an element for each variant: `fallen[u8(s.side)]` needs a numbered enum.
- The name that a receiver gave, back in the answer of a question.

## No case yet

- In a function over `where T in any` that returns `T?`, `return room[0] else none` is refused (`N001`). Bind it with `let` first.
- `(at + 1) & mask` over `u64` adds with a carry into a second word, since `&` is exact. Write `wrap(at + 1) & mask`.
- `c = Camp()` limits each member’s initial list to 256 elements.
- A population in a struct with a type left open.
- A table of texts that a module exports says its type: `export const keywords: [Keyword] = [...]`.

## Plans, saves and releases

These need a plan before the edit, or a release, which a check of one program has not.

- Adding `mark: u8 = 3` to a `Letter` saved across `wait 1 seconds` invalidates the unchanged wait (`LAY07`).
- A release requires `migrate` to widen `low: i16` to `i32` under `low <= high` (`LAY08`).
- A world cannot return the new member’s `flock.Id` in a [crossing](../spec/input.md#handing-a-thing-over) reply (`T048`).

## Tools

- `puckc rename M.go pause` misses `own.go()` and refuses the edit.
- `puckc why` cannot resolve `flock[leader.id].at`. If `leader.id` gives `0:1`, ask about `flock[0:1].at`.
- `puckc plant . --only go` skips `script go()` even when a tick example runs it.
- `puckc ask Sorts.sort` estimates zero. `puckc ask Queues.push --code` shows only `ret`. Neither shows a specialization.
- `puckc ask Flocks.step --code --upper` uses [baseline code](../bootstrap/Compiler/Products/CodeListing.cs) to estimate calls into other modules.
- `property(of: flock)` draws at most 39 places, so nothing that hangs on the 64 of a word is found by it.
- `property(camp: &Camp)` draws no camp with an army.
- The formatter breaks a long range of a result before it breaks the parameters.
- Passing a local slice `tmp[0..4]` beside `&out` has failed with `E011` even for a read-only use; no small program shows it now.

## The running node

- After `wait 2147483648`, `shown(rest.ticks_left)` selects `0` on that tick. The difference overflows `i32`.
- In a pass, `shown(flock[shown(leader)])`.
- What a population costs beside its loops follows the room for it, not the living: the hash of the state after each
  tick, and the copy for the screen if a pass shows it.
- `Meadow` asks with one question for each place. If its sheep could die while a question waits, the answer would meet
  who came after: the name has to be kept beside the question.
- A [fault in the first iteration](../src/stub/team.puck) of a split loop stops all worlds in the process.
- Independent module instances such as two consoles tick in sequence.
- With `cars: [Car; 4096]`, every tick checks all 4,096 scripts even if only one runs.

## Machine code and its time

- [Night Shift’s longest tick estimate](../spec/prices.txt) exceeds an hour even with `kept = 8` in `Moths.steer`.
- `Flocks.step` fills a temporary `found` buffer via `SpatialGrid.query`. `nearest` accepts a block.
- Computing `fog[i]` with `for u in units` per cell stays on one core.
- `for u in &units { u.x = wrap(u.x + 1) }` also stays on one core.
- With two 65,536-element arrays, `dist[i + 256]` appears to overlap `next[i]` despite `i < 65280`.
- The compiler cannot separate `units[i].goal = units[j].x` across cores.
- For `u128` factors, `let left: u256 = s * a * a` multiplies words that are zero, and tests a carry that cannot be.
- `n / d` with a divisor of more than 64 bits divides a `u256` bit by bit.
- `if hit { changed = true }` prevents splitting a loop.
- `ok = false break` prevents splitting even if `if ok { copy(...) }` guards the only later read.
- Both targets increment 64 bytes in two groups of 32. Loops over wider elements stay scalar, `Lists.count_where` and `a[i] = wrap(a[i] + 1)` over `u32` among them.
- `BitGrids.reach_diagonal` loads one 64-bit constant four times.
- On the baseline target `a & ~b` on `u64x4` takes three instructions.
- On the upper target `(a & b) ^ c[0]` loads `c[0]` separately from `vpternlogq`.
- `x ^ u64x4(18446744073709551615)` loads a constant from memory on both targets.
- `(at + 1) & mask` over `u64` adds with a carry into a second word, since `&` is exact. Write `wrap(at + 1) & mask`.
- Squaring `u128(abs(x))` still uses a wide product even for `x: i64 in -1000..1000`.
- Editing one function of a module works out its large constant tables again: what the checker works out is kept in memory,
  not in the build cache.
