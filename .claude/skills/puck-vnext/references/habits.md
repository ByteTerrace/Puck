# Habits from C#, Rust, and Lean that fail in `.puck`

Paths below are relative to `experimental/vNext/`. Check rules against `experimental/vNext/spec/lang.md`, `experimental/vNext/spec/arithmetic.md`, and `experimental/vNext/bootstrap/Compiler/Front/`.

## 1. Calls, arguments, and names

| Habit from C# / Rust / Lean | What `.puck` does | Fix | Source |
|---|---|---|---|
| `f(x, y)` or `f(b = y, a = x)` | Calls and struct constructors require **named arguments in declaration order**, using `=` (not `:`). | Write `f(a = x, b = y)`. Exceptions: `positional fn`, `positional struct` (`Spelling("add", .add)`, or `("add", .add)` where the place says the struct), variadic foreign functions, and built-ins except `atomic_compare_exchange`, `add_carry`, `sub_borrow`, `cpuid`, and SHA steps. Type arguments always come first and unnamed. | `experimental/vNext/spec/lang.md` §4; `experimental/vNext/bootstrap/Compiler/Front/Checker.Calls.cs:293-324,765-792` |
| A method in a struct, an extension or a trait | `x.f(...)` calls a plain function `f` of the module that declares the struct or enum of `x`, with `x` as its first argument. Nothing else is searched and nothing is dispatched (`N010`). | Take the value as the first parameter, `fn push(to: &Queue(T), it: T)`, and write `orders.push(order)`. A place that is only read cannot stand before a function that takes a `&T` (`N011`, `T026`). A function with the name of a member is called as `Module.f(...)` (`N008`). | `experimental/vNext/spec/lang.md` §4; `experimental/vNext/cases/ports.puck`; `Checker.Led.cs` |
| `&&`, `||`, `!`, `a < b < c` | Word boolean operators only, and no chained comparisons (`S007`, `S008`). | Write `and`, `or`, `not`, and join comparisons with `and`. Parenthesize `and` inside `or` and mixed bitwise/arithmetic (`S010`). | `experimental/vNext/spec/lang.md` §4; `experimental/vNext/src/compiler/grammar.puck,944,951` |
| `x++`, `let y = (x += 1)` | No `++`/`--`. Compound assignments (`+=`, `-=`, `*=`, `/=`) are statements, not expressions (`S001`, `S002`). | Write `x += 1` on its own line, and `wrap(x += 1)` or `sat(x += 1)` where the sum may not fit. | `experimental/vNext/spec/lang.md` §4; `experimental/vNext/src/compiler/grammar.puck,926,1552` |
| Recursion without a limit | A function that calls itself states `depth N`, or a formula over its parameters that each call is proved to make smaller (`E004`). With more than one call at each level it also states `bound N`, the most calls in all (`E017`). | `fn best(..., left: u32 in 0..=4) -> i32 depth left + 1`, or `fn total(...) -> u64 depth 64 bound 4096`. A call past a limit takes its `else`, or is a fault. Scripts and shaders have no recursion. | `experimental/vNext/spec/lang.md` §4, `Checker.Recursion.cs` |
| Tail expression return | Functions use `return`. A shader stage or a block passed to a function can end with its result expression. | A call that returns nothing leaves the shader output to a later statement (`A007`). | `experimental/vNext/spec/lang.md` §1, §4, `Checker.Statements.cs` |
| `if (c) { ... }` or newline before `(` | A newline before `(` or `[` starts a new value. | Keep `(` and `[` on the same line. `if` takes no parentheses around its condition. | `experimental/vNext/spec/lang.md` §1 |

## 2. Exact width, `else`, `wrap`, and `sat`

| Habit | What `.puck` does | Fix | Source |
|---|---|---|---|
| Assuming `u32` or `i32` wraps silently | Ordinary `+`, `-`, `*`, unary `-`, and `abs` require proof that the exact result fits (`R001`). | Guard the condition, widen operands, handle failure with `else`, or use `wrap`/`sat` only when intended. | `experimental/vNext/spec/lang.md` §4; `experimental/vNext/spec/arithmetic.md` §3; `Checker.Expressions.cs:2038-2045` |
| Expecting exact width everywhere | Exact width (up to 128 bits, CPU only, never shaders) applies **only** in integer comparisons, array/view indices, slice endpoints, and immediately before `else`—through `+ - * / % & >>`, unary `-`, `sum`, `min`, `max`, `clamp`, `abs`, and `if`. | Bind fallible subexpressions with `let p: i32 = a * b else { return none }`, compute in a wider type, or test before calling. | `experimental/vNext/spec/lang.md` §4, §11; `Checker.Expressions.cs:1968-2045` |
| Passing `a * b` directly to a call | A function argument is a **place** (even for generic functions): it must fit the parameter type or take `else` on its own `let`. | Write `let p: i32 = a * b else { ... }` before the call, or widen the parameter. | `experimental/vNext/spec/lang.md` §4, §11 |
| `sat(a + b + c)` or `sat(fixed_val)` | `sat(...)` applies only to **one** integer operation or `sum` directly inside it, and its operands must already fit (`T019`). | Use `clamp` for fixed-point bounds (fixed ops already saturate after rounding). For integers, break into one op per `sat` only if saturation is truly wanted. | `experimental/vNext/spec/lang.md` §4; `Checker.Calls.cs:856,1192-1201` |
| `wrap(min(a, b) + 1)` or `wrap(5 - 6)` | `wrap(...)` keeps low bits of `+`, `-`, `*`, `sum`, and integer conversions (plus `unit64` `+`/`-`), but stops at `abs`, `min`, `max`, `clamp`, non-integer conversions, and calls. `~`, `wrap`, `sat` need a typed operand. | Write `wrap(5u8 - 6)`. Move `wrap(...)` onto each wrapping op inside `min`/`max`/calls. | `experimental/vNext/spec/lang.md` §4; `Checker.Expressions.cs:1588-1596` |
| Assuming `<<` checks overflow | Source `<<` keeps the low bits by default, while shift count must be proved in `0..bits(T)` (`R004`). | Prove shift count `< bits(T)` (or mask with `& (bits(T) - 1)` when wrapping the count is intended). | `experimental/vNext/spec/arithmetic.md` §3; `Checker.Expressions.cs:1987,2058` |
| Bare decimal or vector literals | Bare integers default to `i32`. Bare decimals (outside shaders) and vectors need context (`T039`). | Add a suffix (`0.1fixed64`), conversion (`fixed64(0.1)`), or type annotation (`let v: fixed64x2 = (1, 2)`). | `experimental/vNext/spec/lang.md` §4; `Checker.Expressions.cs:301,324-356` |
| Arithmetic on `fixed32` | `fixed32` is storage-only; `+ - * /` are refused (`T005`). | Convert to `fixed64`, compute, and convert back. | `experimental/vNext/spec/arithmetic.md` §2; `Checker.Expressions.cs:1925,2369` |

## 3. Ranges decide acceptance

A declared range (`in a..b` excludes `b`; `in a..=b` includes `b`; omitted ends use lane limits) applies to state fields, struct members, array elements, parameters, return values, and locals (`experimental/vNext/spec/lang.md` §4). Integer return upper bounds may name a same-type parameter (`-> T in 0..b`) or `length(view)` for `u64`.

### What the checker proves

- Interval arithmetic over ends, `a / b` excluding zero, `a % b`, bitwise `& | ^` on nonnegatives, `min`, `max`, `clamp`, `abs`, `if`, conversions, and `floor`/`round` (`experimental/vNext/spec/lang.md` §4).
- `x * x >= 0` for a **bare name** `x` (`a is Read && a == b`, `Checker.Expressions.cs:2008`) or in a fixed-point formula.
- `a + (b - a) * t` in fixed point with `a` a name and `t in 0..=1`, plus Bernstein polynomials up to degree 15 and 1,024 product terms (`experimental/vNext/spec/lang.md` §4).
- Difference constraints `a + k <= b` between integer names and view lengths, including `k * 64 + 64 <= n` inside `for k in 0..n / 64` (`experimental/vNext/spec/lang.md` §11).
- Counting `for` accumulators (`n = n + e`, `n = e + n`, `n = n - e`) when `n` is a local or a tick's own field (`experimental/vNext/spec/lang.md` §4).

### Active checker limits (where code must help the checker)

- **No nonnegativity on converted squares:** `i128(a.by) * i128(a.by)` is *not* proved `>= 0`. Bind a local first or write `i128(abs(a.by)) * i128(abs(a.by))` (`Checker.Expressions.cs:2008`; `grade` in `experimental/vNext/src/std/physics/segments.puck`).
- **Packing into a tuple/vector joins lane ranges:** `let (p, q) = (at.p, at.q)` loses `q >= 1` because a vector shares one range across lanes (`experimental/vNext/spec/lang.md` §4, `experimental/vNext/cases/missing/obstacle-5.puck`). Unpack or bind separately.
- **Say a thing once:** `sat(node.worlds[by].children += 1)`, not `x = sat(x + 1)`; `let wait = stack(Type(member = x))`, not `stack(Type)` and an assignment; `f(x = v[i] else 0)`; `v[k]` for lane `k` of a vector (`experimental/vNext/spec/lang.md` §4).
- **No loop counting through `&State`:** `for i in 0..24 { own.lit += 1 }` fails. Accumulate in a local `var` and write `own.lit = found` once after the loop (`experimental/vNext/spec/lang.md` §4).
- **Indirect facts expire across lines:** If `s_top != 0` implies `det > 0`, the checker does not carry `det > 0` to `return` (`experimental/vNext/cases/missing/obstacle-2.puck`). Guard explicitly or return early.
- **Signed division lacks `|n % d| < d` and two-term bounds:** `a % b != 0` proves `b >= 2` in `Integers.floor_divide`, but two-term inequalities like `r >= b - r` in `Integers.nearest_divide` (`experimental/vNext/src/std/maths/integers.puck:31`) remain unproved (`experimental/vNext/cases/missing/obstacle-1.puck`).
- **`wrap` and `sat` drop relational facts** (`experimental/vNext/spec/lang.md` §11).
- **Long decimals in comparisons:** More than 9 fractional digits fail in exact formulas (`R016`, `Formula.cs:285-302`).

## 4. `fixed64` and `unit64`, not floats, in simulation

- **Simulation** forbids `float32` in `state`, `begin`, `tick`, `migrate`, `property`, `example` and `const` (`E001`). Shaders can use `fixed64` and `unit64` on devices with `shaderInt64` (`experimental/vNext/spec/frame.md` §2).
- **Scales (`experimental/vNext/spec/arithmetic.md` §2):** `fixed64` = `i64 / 2^16` (excludes `i64.MIN`), `fixed32` = `i32 / 2^16` (excludes `i32.MIN`), `unit64` = `i64 / 2^62` in `[-2, 2)`.
- **Exact formulas:** `+ - *`, negation, `abs`, `min`, `max`, `clamp`, `if`, constant division, and `sum` stay exact until a rounding point (`let`, field, member, arg, return, index, variable divisor), then round once (RNE) and saturate. Intermediates must fit 192 bits and decimal literals allow at most 9 fractional digits (`R016`, `Formula.cs:301`).
- **`let` breaks ties:** `let half = stride / 2` rounds immediately and forgets its tie to `stride`. Exact `==`/`!=` against a stored fixed value requires the formula to fall on whole raw steps (`R017`, `Checker.Expressions.cs:1770-1771`). Bind the formula with a typed `let` to round first if rounded equality is intended.
- **Variable divisors round first:** A fixed formula cannot divide exactly by a variable divisor (`experimental/vNext/spec/arithmetic.md` §2). Exact rational solves drop to raw `i128` via `raw(...)` / `from_raw(...)` / `unit_from_raw(...)` (as in `experimental/vNext/src/std/physics/segments.puck`).
- **Shader overloads:** Place the `float32` overload immediately after the fixed-point function with identical function and parameter names (`T033`, `Checker.cs:557`, `experimental/vNext/spec/lang.md` §4).
- **Reading state in shaders.** Use `shown(pos - eye)` to subtract in `fixed64` before conversion to `float32`. Use `latest(light)` to keep 64-bit lanes exact. A sampled struct can fill `T` in a call if all its members keep their types. A block passed from a shader can read `shown` and earlier kernel results (`experimental/vNext/spec/lang.md` §1).

## 5. Lanes and generics

- **Closed groups (`experimental/vNext/spec/lang.md` §4):** `unsigned`, `signed`, `integer`, `fractional` (`fixed64`, `unit64`, `float32`; drops `float32` if a `T` parameter has a range), `number`, or an explicit list (`where T in u32, u64`).
- **Type operators:** `bits(T)`, `greatest(T)`, `least(T)`, `unsigned(T)`, `signed(T)`, `wide(T)`, `unit(T)`.
- **Lane parameters:** `N in 1..=4` (or `2..=3`). `TxN`, `fixed64xN`, `unit(T)xN`, and lane-generic structs (`Box(N)`). `N = 1` is the scalar itself; `sum`, `all`, and `any` accept 1 lane inside generic bodies.
- **No implicit broadcast at calls:** Write `fixed64x3(r)` or `u32xN(seed)` explicitly (`experimental/vNext/spec/lang.md` §4).
- **Vector comparisons:** `==` and `!=` compare whole vectors. `<`, `<=`, `>` and `>=` stand only inside `all(...)` or `any(...)` (`T007`, `Checker.Lanes.cs:123,150`).
- **Raw modules cannot export functions that take behaviour** (`fn(...)` parameters, `T040`), nor can modules whose bodies do not travel.
- **`where T in any`** leaves a type open, for a function or a struct (`Queue(Order)`). The body moves, keeps and compares a `T` with `==`, and takes any rule from the caller as `fn(...)`. It has no member, order or size of it (`T049`), `T?` only as a result, and no second type or lane parameter. Not for structs that hold arrays: pass indices (`experimental/vNext/spec/lang.md` §4, `Checker.Open.cs`).
- **Raw modules cannot export generics** (`T040`, `Checker.Generics.cs:106`).

## 6. `property`, `example`, and `workload` blocks

- **Placement and lines** — A function, `tick` or `begin` can have any number of `property` and `example` blocks in either order. Write one statement per line. Put a function’s `workload` blocks last (`X001`). Give each a distinct name when there is more than one (`X009`).
- **`property` limits:** Runs for every generic type except `float32`. Exhausts a single scalar domain up to 400 values; otherwise runs 400 repeatable seeded cases (`experimental/vNext/bootstrap/Compiler/Products/Trials.cs:10,63`). Cannot narrow `T`. On failure, `else { return }` fails the test; `else { return cond }` asserts `cond` (`experimental/vNext/spec/lang.md` §Documentation).
- **`workload` limits:** Draws only integers, fixed-point numbers, `bool`, and their vectors (`X007`, `Checker.Usual.cs:43,54`). Must end by calling its function (or binding it with a typed `let` when the return type picks a generic, `X008`, `Checker.Usual.cs:63,87,108`). Rejects if more than half of draws return or fail (`X010`, `Products/Prices.cs:63`). Literals/constants written in the final call are compiled into the priced copy; drawn values are not (`Checker.Usual.cs:113`).
- **Call records:** `workload` blocks are claims checked by `usual/records` against `experimental/vNext/spec/records/<world>.txt` (branch shares within 0.2, estimated times within 25%). A leading comment starting `Gallery model, not recorded` skips `usual/records` only for models of unported gallery code citing file and line (`experimental/vNext/spec/budget.md` §2).

## 7. Control flow, enums, views, and state

- **Exhaustive `match`, no `else`:** Cover every enum variant; `else` is forbidden (`A010`, `A012`, `Checker.Statements.cs:1233,1238`). Drop redundant enum qualifiers (`T037` flags `Enum.variant` when type is known).
- **Optionals (`T?`):** Cannot `match` directly (`T032`, `Checker.Statements.cs:1141`). Unwrap with `let x = e else { return ... }` (every path in `else` must exit, `A011`), `if let x = e`, or `a else b else default`. A `return` of a function that gives `T?` takes a choice with `none` on one side: `return if a > b then a else if b > a then b else none` (`experimental/vNext/cases/arms.puck`).
- **Views:** `[T]` is read-only (accepts narrower element ranges); `&[T]` is writable (requires identical element ranges). Write `0` for prefix slices (`v[0..n]`). Stack buffers from `stack([T; N])` max out at 1 MiB (`R008`) and cannot escape (`E011`, `Checker.Statements.cs:230`).
- **Walks:** `for d in depths` goes over the elements of an array, a view or a constant table (its rows with texts and tuples too), first to last, as `for i in 0..length(depths)` with `d` for `depths[i]`; `count`, `sum`, `any`, `all`, `min` and `max` take the same loop. The element is a value that is read: `for d in &depths`, a pair `for (i, d) in depths` and elements that hold arrays are refused (`T048`), so count and write `depths[i]` there (`experimental/vNext/spec/lang.md` §4, `experimental/vNext/cases/walks.puck`, `experimental/vNext/cases/refused/T048-9.puck`).
- **Loop limits:** `while` requires `bound N` in worlds and `experimental/vNext/src/std` (`S005`, `experimental/vNext/src/compiler/grammar.puck`; `unbounded` is node-only, `E002`). A counted `for` needs no `bound` up to 2³²−1 iterations (`R009`, `experimental/vNext/spec/lang.md` §4).
- **Owner calls (`&state`):** Inside a tick, a call taking `&state` must stand alone as a statement, `if` condition, binding value, or assignment value, and expires prior state proofs (`T036`, `experimental/vNext/spec/lang.md` §8).
- **Random draws:** declare `random sea` beside `state` (no state is kept). `next_random(sea)` counts per run of `begin` or `tick`; `random_at(sea, j)` takes index `j`; a `random land timeless` source takes `random_at` only. Draws stand only in `begin`, `tick` and scripts (`E005`); mixing forms is `T042`; two draws that can share an index are `R019` (`spec/lang.md`, "Random draws"; `Checker.Draws.cs`). In loops prefer `random_at(sea, 4 * i + k)`: four words share one Philox block.
