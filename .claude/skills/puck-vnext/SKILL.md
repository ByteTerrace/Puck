---
name: puck-vnext
description: >-
  Use when writing, checking, testing, or speeding up Puck vNext .puck code
  (experimental/vNext: std, worlds, property, example, workload, puckc). Not for the
  current engine's .puck DSL (puck-dsl), World C# (puck-world), or compiler C#.
---

# Writing Puck vNext code

Puck vNext is a deterministic, fixed-point simulation language with a decidable range and exact-formula checker (`experimental/vNext/spec/lang.md`, `experimental/vNext/spec/arithmetic.md`). You write `property`, `example`, and `workload` blocks right beside functions—there is no separate proof assistant.

Set up `puckc` from `experimental/vNext` (`experimental/vNext/spec/author.md`):

```powershell
function puckc { dotnet experimental/vNext/bootstrap/Compiler/bin/Release/net11.0/puckc.dll @args }
```

```sh
puckc() { dotnet experimental/vNext/bootstrap/Compiler/bin/Release/net11.0/puckc.dll "$@"; }
```

**Token hygiene:** Read this page and the matching file under `references/` first. Look up signatures and docs with `puckc ask <name>` or `puckc reference experimental/vNext/src/std` (`experimental/vNext/src/std/README.md`). Search long specs by heading rather than reading them whole.

Paths starting with `spec/`, `src/`, `design/`, or `bootstrap/` are relative to `experimental/vNext/`.

## The loop

1. **Settle the contract and ranges.** Decide what is exact, how ties break (RNE for fixed point), what fails (`T?` vs clamp), and what declared ranges keep formulas in `i128` or 256 bits.
2. **Write the plain version, its `property`, and edge `example`s first.** Follow the math directly. Run `puckc check <path>`. Exit code 0 means it passed. The summary reports what ran or came from the cache, and names each file given that holds no `property` and no `example`. The code of every module is made before the check says that all checks passed. Use `--json` for diagnostics only. Run `puckc format <path> --check` before finishing (`experimental/vNext/bootstrap/Compiler/Program.cs`).
3. **Plant faults (required).** Break the body on purpose—drop a branch or face, flip a sign, shift rounding by half a step, or swap bounds. `puckc check` must refuse every plant with `X004` (`experimental/vNext/bootstrap/Compiler/Products/Trials.cs`). Restore the body. `puckc plant <path>` plants one simple mistake at a time in the constants and functions of a module, tells each that no block notices and names the functions that no block reaches (`experimental/vNext/spec/lang.md` §Documentation). If a plant passes, strengthen `property` (add symmetry, inverse, or optimality laws) or add a targeted `example` (`experimental/vNext/src/std/physics/segments.puck`, `experimental/vNext/src/std/physics/boxes.puck`).
4. **Write the fast version second.** Keep the same signature and `property` sentence (or check equivalence against the plain oracle). Make one speed change at a time.
5. **Read emitted machine code.** Run `puckc ask Module.function --code` (or `"Module.fn'u64"` for a generic specialization). Check byte size, instruction count, spills, Zen 2 latency, uops, and recorded branch/loop counts (`experimental/vNext/bootstrap/Compiler/Products/CodeListing.cs`). `puckc ask Module.function --code <path>` lists a function of the program at `<path>`. A line ends with the constant that its number is worth, `and rax, 4095` with `; in_page = page - 1`, for the constants that the function reads, by itself or in a function that it calls. A number that only happens to equal another constant, or that the compiler made of one (a division that became a shift), stays bare (`experimental/vNext/bootstrap/Compiler/README.md`).
6. **Check prices.** Run `puckc prices` from `experimental/vNext` to compare usual and longest Steam Deck estimates against `experimental/vNext/spec/prices.txt` (`experimental/vNext/bootstrap/Compiler/Products/Prices.cs`). Do not pass `--keep`.
7. **Check both targets.**
   - **Zen 2 (Steam Deck):** Modeled directly by `puckc prices` and `puckc ask --code`. Avoid microcoded `pdep`/`pext` and watch `blsi` (`experimental/vNext/bootstrap/Compiler/Lower/Deposits.cs`, `experimental/vNext/spec/best.txt`).
   - **Zen 4 (Steam Machine):** `puckc ask Module.function --code --upper` compiles for the upper end (`pdep`/`pext` kept) and prices on the Zen 4 core (`experimental/vNext/bootstrap/Compiler/X64/Zen4.cs`, `experimental/vNext/design/zen4/README.md`); `puckc prices` stays on Zen 2. Compare hardware timings against `experimental/vNext/spec/best.txt` over unseen cases.

Run relevant laws (`front/examples`, `front/refused`, `front/proofs-hold`, `usual/records`) when changing `experimental/vNext/src/std/` or worlds (`experimental/vNext/README.md`). See [references/loop.md](references/loop.md) for details.

## Never game

- **Never widen a declared range** to silence `R001` or `R015` (and never narrow a caller's domain to dodge real cases without changing and documenting the contract).
- **Never weaken an `property` sentence**, narrow its test range to dodge a failing case, or delete an `example` to make a check pass.
- **Never hide a real failure with `sat`, `wrap`, `clamp`, or `max(d, 1)`.** Use them only when the contract intends saturation, wrapping, or clamping. Where a fallback is truly unreachable mathematically (as in `experimental/vNext/src/std/physics/segments.puck`), comment why.
- **Never edit a `workload` block** (its ranges, inputs, or guards) to make `puckc prices` look faster. `workload` is a claim about real calls checked by `usual/records` (`experimental/vNext/spec/budget.md` §2).
- **Never edit `experimental/vNext/spec/prices.txt` or run `puckc prices --keep`.** Only the landing updates the recorded board (`experimental/vNext/spec/budget.md` §2).
- **Never add `Gallery model, not recorded`** to skip `usual/records` unless the block actually models an unported gallery source and cites its file and line (`experimental/vNext/spec/lang.md` §Documentation, `experimental/vNext/spec/budget.md` §2).

If a claim cannot be proved or a plant survives, say which case failed and why.

## A worked module

Modeled on `experimental/vNext/src/std/maths/integers.puck` and `experimental/vNext/src/std/physics/boxes.puck`:

```puck
/// Small integer and box helpers.
module Sample

/// Axis-aligned box over two or three lanes.
export struct Box { least: fixed64xN greatest: fixed64xN } where N in 2..=3

/// Returns `a / b` rounded up toward positive infinity.
export fn ceil_divide(a: T in 0.., b: T in 1..) -> T in 0..=a where T in integer {
  if a == 0 { return 0 }
  let before = (a - 1) / b
  return before + 1
}

property(a: T in 0.., b: T in 1..) {
  ceil_divide(a = a, b = b) == wrap(a / b + (if a % b == 0 then 0 else 1))
}

example { ceil_divide(a = 7u32, b = 3) == 3 }

workload(a: u64 in 0..1048576) { ceil_divide(a = a, b = 64) }

/// Returns `a` aligned up to a multiple of `to`, or `none` on overflow.
export fn align_up(x: T, to: T in 1..) -> T? where T in unsigned {
  let past = x % to
  if past == 0 { return x }
  let more = wrap(to - past)
  if x > wrap(~T(0) - more) { return none }
  return wrap(x + more)
}

property(x: T, to: T in 1..) {
  let down = x - x % to
  let up = align_up(x = x, to = to) else { return down != x and wrap(~T(0) - down) < to }
  up % to == 0 and up >= x and wrap(up - x) < to
}

/// Clamps `point` to `of` across two or three lanes.
export fn nearest(of: Box(N), point: fixed64xN) -> fixed64xN where N in 2..=3 {
  return max(of.least, min(point, of.greatest))
}
```

Put `///` on modules, exports, and exported members, and name declarations in comments as links, `[n]`, `[Queues.pop]`, `[Shape.side]`, which are checked and follow a rename; backticks hold plain code text (`experimental/vNext/spec/lang.md` §Documentation). Put any number of `property` and `example` blocks in either order before `workload` (`X001`). In an example, `property(...)` calls the nearest preceding property for that declaration.

Use `puckc ask Chance` for signatures and summaries in file order. A lowercase query such as `puckc ask chance` also points to the module. Use `puckc explain T011` to compare cases and `puckc explain T011.stack` for the local buffer correction. `puckc ask` of a constant says what its formula is worth and lists, after the places that read it, the uses that reach it through the constants made of it (`experimental/vNext/cases/aliases.puck`).

## Habits from C#, Rust, and Lean that fail

| Habit | What `.puck` requires |
|---|---|
| Positional or reordered call args | Name arguments and struct members in declaration order: `f(a = x, b = y)` (`T033`, `T021`); what has to be worked out first may come first. A `positional struct` for the rows of a table takes none: `const spellings: [Spelling] = [("add", .add, .two), ...]` (`experimental/vNext/cases/spellings.puck`). |
| Naming the module at each call about a value, or a method in a struct | A function of the module that declares the type stands after the value: `orders.push(order)` for `Queues.push(to = &orders, it = order)`, `state.count(3)` in a tick. Its first parameter takes the value, one argument left alone needs no name, and the module needs no `import` (`experimental/vNext/cases/ports.puck`). `N010` says what does not fit. |
| Assuming silent wrap or unchecked math | Math is proved in range. Exact width applies in comparisons, indices, slice ends, before `else`, and in every place that says its type: only the result must be proved to fit (`R001`). |
| Converting integers at a place, `take(i = i32(i))` | Write `take(i = i)`. A result, argument, member, assignment or typed `let` takes an integer of any type that is proved to fit. |
| An `else` that cannot happen, or a check asked again inside | Say it in the signature: `fn left(bag: u32, taken: u32) -> u32 where taken <= bag`, `where result <= length(v)`, `struct Span { low: i32 = 0 high: i32 = 0 } where low <= high`. The caller proves it, or its call takes an `else` (`R020`, `R021`). A struct with facts lies in `state` and arrives through an input, and a `script` header takes a `where` as a function does. A fact speaks of numbers up to 64 bits, and a `where` that no arguments can satisfy, as `where x < y and y < x`, is refused with each comparison that takes part (`T047`). |
| Writing two members of such a struct one after the other | Write it whole: `s = Span(low = a, high = b)`. |
| Expecting `wrap` to cut each step | `wrap` cuts only its result; what stands in it is exact. To cut in the middle, write a second `wrap` or a conversion there: `wrap(wrap(a + b) / 2)`. |
| Using `sat` on `fixed64` or compound ops | `sat` takes one integer op only (`T019`). `wrap` takes integers or `unit64`. Fixed ops saturate after rounding. |
| Relying on `let` to stay exact or linked | `let` rounds fixed formulas and breaks ties to inputs (`R017`). `let (p, q) = (a, b)` joins lane ranges. |
| Using floats in simulation | `float32` is forbidden in `state`/`tick`/`begin`/`property`/`example` (`E001`). Use `fixed64` or `unit64`. |
| Writing `&&`, `||`, `!`, `a < b < c` | Use `and`, `or`, `not`, and join comparisons with `and` (`S007`, `S008`). |
| Implicit vector broadcast or `v < w` | Construct explicitly (`fixed64x3(x)`). `v == w` and `v != w` compare whole vectors; ask about an order with `all(...)` or `any(...)` (`T007`). |
| A callback, a closure in a variable, `return` from a block | A parameter `do: fn(i: u32)` takes a block, `do = (i) { ... }`, or a function's name. It exists while compiling: call it or hand it on (`T045`). The block's last expression is its value, and nothing leaves it early (`T044`). |
| `fn first<T>(items)`, an interface for `T`, a copy for each struct | `fn first(of: [T], that: fn(it: T) -> bool) -> T? where T in any`. The rule is a block of the caller (`T049`). See `Lists`, `Queues`, `Sorts.sort`. |
| `match` with `else` or on `T?` | Cover every variant with no `else` (`A010`, `A012`). Unwrap `T?` with `else`/`if let` (`T032`). A `return` of a function that gives `T?` takes `none` on one side of a choice: `return if x >= 0 and x <= 9 then u8(x) else none` (`experimental/vNext/cases/arms.puck`). |
| Recursion as it comes, or a stack of frames by hand | Say how deep in the header: `fn best(..., left: u32 in 0..=4) -> i32 depth left + 1` is proved and counts nothing; `depth 64 bound 4096` counts levels and all calls, and a call past them takes its `else` or is a fault (`E004`, `E017`). |
| Counting a timer down, flags for what comes next | `script knock(at: u32 in 0..4) { ... wait 2 seconds ... wait until c }` (or one for each struct or member: `cars[i].ride(...)`, `flock[id].graze(...)`, `camps[c].army[id].heal()`); ask `knock.running`/`knock.ticks_left`. Traps: locals read after `wait` must declare their type (`A013`), state facts do not survive `wait`, only a `script` may `wait` (`E015`) and cannot start/stop itself (`E016`). See `experimental/vNext/spec/lang.md` §Scripts. |
| A flag tested after every `wait` to break off a phase | `until staggered { ... } else { ... }` runs its block until the condition holds, `until 3 seconds { ... }` (or `ticks`) until the time is over. The script leaves the block from wherever it waits and runs the `else` in that tick; a block that ends by itself skips the `else`, which can be left out. Traps: only in a script (`E015`), a local that the condition reads declares its type (`A013`), `ticks_left` is 1 while it waits inside. See `experimental/vNext/spec/lang.md` §Scripts, `experimental/vNext/cases/until.puck`. |
| Fixed array with alive flags for things that come and go | `flock: [Sheep; ..=200]`, `flock.add(s)` -> `flock.Id?`, `flock.remove(id)`, `for (id, s) in &flock`, `flock[id]` (missing once removed, even after slot reuse); in passes use `if let s = shown(flock[n])`. A struct in state can hold one (`camps[3].army`, names of type `Camp.army.Id`), and its members have scripts as those of any population, also in the form that takes the member's name: `script roam(id: Herd.flock.Id, u: &Moth, p: u32 in 0..=6)` (`experimental/vNext/cases/crews.puck`, `experimental/vNext/cases/herds.puck`). Traps: no member ref after removal (`E014`), no views or populations in members, handed blocks cannot add/remove (`T036`). See `experimental/vNext/spec/lang.md` §Populations. |
| A loop with a counter to count, add up, test or find the least | `count(for b in boats where b.moored)`, `sum(for b in boats where b.moored { b.cargo })`, `any(for b in boats where b.distress)`, `all(for d in depths { d >= 4 })`, `max(for (id, b) in boats where not b.moored { b.draft }) else 0`, over a range, the elements of an array, a view or a table of numbers, or a population. `min` and `max` give `T?`. Traps: `count` takes no block (`T018`), a `sum` that may not fit takes a wider type in its block (`R001`), no query in a constant or a shader (`E002`). See `experimental/vNext/spec/lang.md` §Queries, `experimental/vNext/cases/shore.puck`. |
| A counter only to read each element, `for i in 0..length(depths)` | `for d in depths { if d < least { least = d } }` goes over the elements of an array, a view or a constant table (its rows with texts and tuples too), first to last. It is checked and compiled as the counted loop with `d` for `depths[i]`. A query takes it too: `max(for d in depths where d > 0) else 0`. Traps (`T048`): the element is a value that is read, so `for d in &depths` and a pair `for (i, d) in depths` are refused; to write an element, to use its index or to go over structs that hold arrays, count and write `depths[i]`. See `experimental/vNext/spec/lang.md` §Operators and loops, `experimental/vNext/cases/walks.puck`. |
| A check after every write that the fields of the state still add up | `state { ... } where vault + escrow + purse == 10000`. It is known where `begin`, `tick` and a function that takes `&State` begin, and proved where they end, at each `return` and before the state is handed to a function (`R021`); between those places the fields are written one after the other, as `own.vault = own.vault - pay` then `own.escrow = own.escrow + pay`. Traps: `sat`, `wrap` and a fixed-point field end what is known of a sum, a loop that writes one of the fields loses it, a script writes such a field through a function that takes `&State`, and a `raw` module's state has none (`T047`). See `experimental/vNext/spec/lang.md` §Facts, `experimental/vNext/cases/vault.puck`. |
| A count written beside its table, type ends by hand, text compared byte by byte | `const rails: [Rail] = [...]` counts itself: `length(rails)`. `greatest(T)` and `least(T)` give the ends of a type. A constant holds text (`const greeting = "hello"`, a `text: [u8]` member of a table row), and `==` compares two views: `keywords[i].text == w`. A constant calls a local function with a table or a block, and an `example` may follow a constant. A block is a value where a constant takes one, `const largest: u32 = { ... }`, as an element of a list and in a table formula: its last expression is the value (elsewhere `S001`; a constant without a type is no block, `T022`). `const stub_block = page` makes a constant of another. See `experimental/vNext/spec/lang.md` §Built-ins, `experimental/vNext/cases/words.puck`, `experimental/vNext/cases/given.puck`. |
| A product of two `u128` cut or split by hand | `let n: u256 = a * b`. `u256` and `i256` are asked for by a place that says so; they have no vectors, shaders, loop counters or facts (`experimental/vNext/spec/lang.md` §Integers of 256 bits). |
| Doing per-element frame work on CPU or in state | `pass scaled: compute(777) { kernel(i: element_index) -> u32 { ... } }`, read later as `scaled[n]` with `n` proved in range. Traps: constant count `1..=4,194,240`, 32/64-bit number or vector return only, frame-only (never enters simulation state). See `experimental/vNext/spec/lang.md` §Passes. |

Full table and active checker gaps (including what `raw`/`from_raw` *do* now support): [references/habits.md](references/habits.md).

## Most frequent diagnostics

`R001` is by far the most common refusal in the lead's judges. Ordering after `R001` reflects authoring friction and front-end check sites (raw judge counts are not in this checkout).

| Code | Cause | Right fix | Wrong fix to avoid |
|---|---|---|---|
| `R001` | Cannot prove value fits its type (or > 128 bits outside a `u256`/`i256` place, or `abs(MIN)`) | Guard the condition, widen operands, or bind `let x: T = expr else { ... }` | Blind `sat(...)` or `wrap(...)` that hides real overflow or underflow |
| `R015` | Value outside declared range `in a..b` or return bound | Fix the math, guard the write, or check caller contract | Widening the declared range or adding silent `clamp(...)` |
| `R002` | Divisor may be zero | Require `in 1..` or bind divisor and handle `== 0` first | Silent `max(d, 1)` or `if d == 0 then 1 else d` |
| `R016` | Fixed formula > 256 bits or decimal > 9 digits | Narrow ranges or round one intermediate with a typed `let` | Dropping precision everywhere or switching to `float32` |
| `T001` | Type mismatch (or missing explicit cast / broadcast) | Convert explicitly (`i64(x)`, `fixed64x3(x)`) or match types | Wrapping in `wrap(T(...))` to silence a mismatch |
| `T033` | Missing, wrong, or out-of-order arg/member name | Name args/members in declaration order (`a = x, b = y`) | Turning the fn into `positional fn` to skip names |
| `T032` | Unhandled `T?`, or `else` on non-fallible expression | Unwrap with `let x = e else { ... }` or `if let`; drop dead `else` | Magic sentinel value or dropping `?` from a fallible API |
| `T039` | Cannot infer type of decimal, vector, `let`, or `~`/`wrap`/`sat` | Add a type (`let x: fixed64 = ...`) or suffix (`wrap(5u8 - 6)`) | Blindly defaulting everything to `i32` or `float32` |
| `T041` | Generic `T` or lane count `N` disagrees across args/result | Align arg types/lanes or annotate the result (`let m: u64 = ...`) | Duplicating monomorphic copies prematurely |

All codes, `R011`/`R012`/`R017`/`T002`/`T019`, `X001`–`X010`, and source citations: [references/diagnostics.md](references/diagnostics.md).

## What to copy

| Need | Start from (`experimental/vNext/src/std/`) |
|---|---|
| Integer division, modulo, alignment, `gcd`, `inverse_mod_power_of_two` | `integers.puck` |
| Bit masks, Morton spread/gather, `low_mask`, `ceil_power_of_two` | `bits.puck` |
| Vectors, dot/cross, `within_distance`, `unit`, `mix` + shader overloads | `vectors.puck` |
| Axis-aligned boxes, `clip_segment`/`clip_segment3`, `closest_point`, `workload` | `boxes.puck` |
| Exact `i128` geometry, symmetry `property` sentences | `segments.puck` |
| Quaternions, `unit64x4`, exact tie-breaking | `rotations.puck` |
| Bounds-checked view copy/clear/equal, `u64x4` loops | `views.puck` |
| Search, count, shuffle and sort anything by a rule | `lists.puck`, `sorts.puck` (`sort`) |
| A queue of any struct in state | `queues.puck` |
| A list that grows in room that its owner gives, and a hash map that finds its entries by key | `lists.puck` (`List`), `maps.puck` (`Map`) |
| Unsigned integers of any size, as views of 64-bit words | `bigintegers.puck` |
| A table of texts and a lookup in it | `experimental/vNext/cases/words.puck` |
| Stable sort over parallel `keys`/`ids` views | `sorts.puck` (`sort_by_key`) |

All `experimental/vNext/src/std/` modules and language-pattern index: [references/std-index.md](references/std-index.md).

## Where to read more

| For | Read |
|---|---|
| Full C#/Rust/Lean habits table, ranges, formulas, generics, `property`/`workload` | [references/habits.md](references/habits.md) |
| Full diagnostic-to-fix table ordered by frequency | [references/diagnostics.md](references/diagnostics.md) |
| Find out why a world stopped (a loop past its `bound`, a call past its `depth`, an exception): it stops alone with the state after its last good tick, and other worlds of the run go on. `puckc run` prints the tick, line and values, and `puckc why <path>`, without a field, repeats it. When a run ends, `puckc run` also names each script that has waited at a `wait until` for 600 ticks or more, and the tick since which its condition has not held. | `experimental/vNext/spec/author.md` §Mend a world that stopped |
| Trace a field, a script's current wait, `.running` or `.ticks_left` with `puckc why`. For compute passes, follow the sampled state at a tick. | `experimental/vNext/bootstrap/Compiler/README.md` §Asking why |
| Plain→plant→fast loop, `puckc ask --code`, `puckc prices`, Zen 2 vs Zen 4 | [references/loop.md](references/loop.md) |
| Find what is worth making faster or defining once: `puckc uses [functions\|constants\|tables] [paths] [--most n]` ranks what the code names by how often all uses of one thing run in a tick, counted over the worlds, with the places. `puckc uses numbers [--upper]` ranks the numbers as they are written, with their spellings, the constants that share a value, and the places where the machine code holds a number in a longer form than it needs. `puckc uses pieces` ranks computations of two to six operations by the cycles that the price model gives them in a tick. `puckc find "max(x, y) - min(x, y)" [paths]` lists each place whose code is that expression, with its runs in a tick, cycles and machine code; `a` to `k` stand for constants. `puckc ask <name>` shows the row of one thing. | `experimental/vNext/bootstrap/Compiler/README.md` §What a program uses |
| Tell whether a change to a shader, or to what writes shaders, made a frame faster: `puckc run <world> --out <dir> --fresh --seed 1 --frames 15000` draws in a hidden window as fast as the card can and prints the time of each pass. Run both versions in turn, several times, and compare the means. In a play the card lowers its clock, so those times say little. | `experimental/vNext/spec/frame.md` §7 |
| Find functions by what their machine code is like: `puckc facts "leaf and spills > 0"` (columns such as `bytes`, `checks`, `dear`, `calls`; `--by <column>`, `--upper`) prints one row for each, ranked by what it costs in a tick, with the lines of checks and dear instructions that the question names. | `experimental/vNext/bootstrap/Compiler/README.md` §What a function is like |
| Changing the lexer, parser or formatter (`experimental/vNext/src/compiler`): `puckc` reads sources with these modules through a seed, so after an edit run `puckc seed` (it writes `seed/front.code`), build, and `--law compiler/same`. The search for cycles of calls (`experimental/vNext/src/compiler/cycles.puck`) takes at most 65,536 functions and 131,072 calls in one question. The words of a message stand where the mistake is found, as one text whose form `experimental/vNext/src/compiler/said.puck` says | `experimental/vNext/bootstrap/Compiler/README.md` §The front end in Puck |
| A test of the language or a new refusal is a file, not a string in C#: a program under `experimental/vNext/cases`, a refused one under `experimental/vNext/cases/refused` named by its code, with `// says CODE ...` comments for what the check must say. `puckc check --say <file>` writes what the check says of it today (read it before you keep it), and `puckc check --each experimental/vNext/cases` checks each file as a program of its own. What `puckc explain` shows are files under `experimental/vNext/explain`. The code blocks of a page are checked too (`front/cases`, `puckc check --each <page.md>`): a `puck` block that begins with `module` is a whole program and must check, and every other block must read as module items, as members of a `state` or a `world`, or as statements, with `...` for code left out. Write code in a page that checks | `experimental/vNext/cases/README.md`, `experimental/vNext/spec/lang.md` §Diagnostics |
| Complete index of all `experimental/vNext/src/std/*.puck` modules | [references/std-index.md](references/std-index.md) |
| Language, arithmetic, budget, and world tutorial | `experimental/vNext/spec/lang.md`, `experimental/vNext/spec/arithmetic.md`, `experimental/vNext/spec/budget.md`, `experimental/vNext/spec/author.md` |
| Doc/message wording and hardware comparison table | `experimental/vNext/spec/words.md`, `experimental/vNext/spec/best.txt`, `experimental/vNext/spec/budget.md` |
