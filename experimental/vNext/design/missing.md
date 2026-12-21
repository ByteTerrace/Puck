# What is missing

## Writing a world

- After `wait 2147483648`, `shown(rest.ticks_left)` selects `0` on that tick. The difference overflows `i32`.
- `wait 2 seconds` cannot use a fighter’s own clock, `fighter.time`.
- `script ride(car: &Car)` cannot run on optional elements of `[Car?; 4]` (`T026`).
- In a fixed array, `cars[0].ride()` cannot start `cars[1].ride()` (`E016`).
- Another module needs an exported function to start `M.go()`.
- `let (floor, open) = cars[0]` counts the hidden script member (`T004`).
- Adding `mark: u8 = 3` to a `Letter` saved across `wait 1 seconds` invalidates the unchanged wait (`LAY07`).
- `puckc rename M.go pause` misses `own.go()` and refuses the edit.
- `puckc why` cannot resolve `flock[leader.id].at`. If `leader.id` gives `0:1`, ask about `flock[0:1].at`.
- For two populations, `a = b` prints `[u32; ..=1]` twice without explaining why the assignment fails.
- `units: [Unit; ..=8]` cannot be local, and in a struct its members cannot have scripts (`T048`).
- A world cannot return the new member’s `flock.Id` in a [crossing](../spec/input.md#handing-a-thing-over) reply (`T048`).
- A release requires `migrate` to widen `low: i16` to `i32` under `low <= high` (`LAY08`).
- `state = State(row = [1, 2])` cannot initialize an array from a list.
- `c = Camp()` limits each member’s initial list to 256 elements.
- Ticks reject `stack(State)` and `stack(Board)`. Try moves on `stack([Board; 1])`.
- Simultaneous claims on `gem.owner` need separate decision and update loops. `for i in 0..2 at once` fails.
- `compute(2, 2)` needs a flat grid such as `compute(4)` with `i % 2` and `i / 2`.
- A tick cannot read `grid[0]` from a compute pass.
- `E007` says `latest(x - y)` accepts matching `fixed64` fields, but the call fails. Use `latest(x) - latest(y)`.

## Writing a library

- `const file_a = set_of(that = (column, _) { column == 0 })` cannot hand over a behaviour (`T046`).
- `previous_prime(n = 3) == 2` cannot compare an optional with a value (`T032`).
- In a function over `where T in any` that returns `T?`, `return room[0] else none` is refused (`N001`). Bind it with `let` first.
- `any`, `all`, `sum`, `min` and `max` cannot take a view, so each needs a loop.
- The `else` of `Span(low = a, high = b)` lacks the fact `b < a`.
- Writing `w.to[w.used] = b` through a byte view loses the bound for `w.used += 1`, even for a `u32` counter.
- After `let q = stack([Span; 1])`, `q[0].low = 4` needs proof even with `high = 5` by default.
- `where a <= b` excludes integers of 128 and 256 bits, so it fails with `where T in integer`.
- `return ~0u64 - 1` needs proof (`R001`), as if `~0u64` could be any number.
- With `const big: [u256; 4]`, `total(v = big)` cannot take the table as a view (`T011`), as with a table of structs.
- A function over `TxN` with `N in 1..=4` does not take a single `u256`.
- `floor(x * x * x * x)` into an `i256` has to fit `i128` first (`R007`).
- `where y * width + x < length(map)` requires a constant multiplier.
- There is no fact `apart(a, b)` for disjoint views.
- Facts cannot read elements to check an inverse index such as `cell_of[unit_at[c]] == c`.
- `return test(do = (i) { x = i i > 0 })` fails even when nothing reads `x` later. Bind the result first.
- A behaviour cannot specify a call limit, so `sum += i` needs its own bound.
- `by: fn(v: u32) -> u32` cannot require `v > 0`.
- For generic `more`, replace `by = more` with `by = (v) { more(v = v) }`.
- Positional `at(3, (i) { ... })` fails. Pass a named function.
- A behaviour cannot take `row: [u32]`. Pass an index.
- A block cannot exit with `if i == 3 { return }`.
- A struct cannot bundle rules such as `at: fn(i: u32) -> u8`.
- `where T in any` excludes structs with arrays. A rule cannot take `&T` to inspect them in place.
- An open function cannot allocate `stack([T; 1])` or keep a local `var x: T?`.
- `Pair(T, U)` cannot leave both types open.
- Types cannot take ranges as in `Queue(u8 in 0..4)`.
- `Queue(T, 32)` cannot take a capacity alongside `T`.
- `const n: u32 = same(x = 1u32)` cannot call a function over `any` directly.
- For `N in 2..=3`, `if N == 3 { return v.z }` fails for two lanes.
- A result cannot have type `Tx(N + 1)`.
- Even bounded recursion like `parse(i = i - 1)` needs an explicit stack.
- Views cannot grow with `items.add(x)`.
- `Lists.first(of = keywords, ...)` cannot take a table of structs as a view (`T011`): write the loop.
- A table of texts that a module exports says its type: `export const keywords: [Keyword] = [...]`.
- Functions cannot take `&local` for a local struct or `&bool` for a flag.
- Passing a local slice `tmp[0..4]` beside `&out` can fail with `E011` even for a read-only use.
- `g(s = s[i..] else "")` needs a separate binding.
- `match` rejects numbers and text, including `'('` and `"tick"`.
- `let t: i64 = max(a * b * a, c) else { ... }` is refused past 128 bits (`R001`), while `a * b * a else { ... }` is not. The same holds for `min` and `if`.
- Discarding a function result requires `let _ = slip(...)`.

## Compiling and running

- `twice(do = (i) { n = random_at(sea, i) })` passes even if `twice` supplies `1` twice.
- `puckc plant . --only go` skips `script go()` even when a tick example runs it.
- `size(Pair(T))` reports an extra `N001` after `T049`.
- `puckc ask Sorts.sort` estimates zero. `puckc ask Queues.push --code` shows only `ret`. Neither shows a specialization.
- `puckc ask Flocks.step --code --upper` uses [baseline code](../bootstrap/Compiler/Products/CodeListing.cs) to estimate calls into other modules.
- [Night Shift’s longest tick estimate](../spec/prices.txt) exceeds an hour even with `kept = 8` in `Moths.steer`.
- `Flocks.step` fills a temporary `found` buffer via `SpatialGrid.query`. `nearest` accepts a block.
- A [fault in the first iteration](../src/stub/team.puck) of a split loop stops all worlds in the process.
- Independent module instances such as two consoles tick in sequence.
- With `cars: [Car; 4096]`, every tick checks all 4,096 scripts even if only one runs.
- Computing `fog[i]` with `for u in units` per cell stays on one core.
- `for u in &units { u.x = wrap(u.x + 1) }` also stays on one core.
- With two 65,536-element arrays, `dist[i + 256]` appears to overlap `next[i]` despite `i < 65280`.
- The compiler cannot separate `units[i].goal = units[j].x` across cores.
- For `u128` factors, `let left: u256 = s * a * a` multiplies words that are zero, and tests a carry that cannot be.
- `n / d` with a divisor of more than 64 bits divides a `u256` bit by bit.
- `if hit { changed = true }` prevents splitting a loop.
- `ok = false break` prevents splitting even if `if ok { copy(...) }` guards the only later read.
- Both targets increment 64 bytes in two groups of 32. Loops over wider elements stay scalar, `Lists.count_where` and `a[i] = wrap(a[i] + 1)` over `u32` among them.
- `Boards.bishop_attacks` loads one 64-bit constant four times.
- On the baseline target `a & ~b` on `u64x4` takes three instructions.
- On the upper target `(a & b) ^ c[0]` loads `c[0]` separately from `vpternlogq`.
- `x ^ u64x4(18446744073709551615)` loads a constant from memory on both targets.
- `(at + 1) & mask` over `u64` adds with a carry into a second word, since `&` is exact. Write `wrap(at + 1) & mask`.
- Squaring `u128(abs(x))` still uses a wide product even for `x: i64 in -1000..1000`.
- The [Ryzen 9 5950X](../spec/vectors/cpuid.txt) gets the baseline expansion of `deposit` despite its fast `pdep`.
