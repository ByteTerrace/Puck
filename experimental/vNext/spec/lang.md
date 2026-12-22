# Language reference

[Make a world](author.md) · [Numeric results](arithmetic.md) · [Effects](pir.md#4-effects-and-the-verifier)

Jump: [1. Source & passes](#1-source-and-drawing) · [2. Migration](#2-migration) · [3. Seats](#3-seats) ·
[4. Values & control](#4-values-and-control) ([types](#types-and-literals), [ranges](#ranges), [facts](#facts),
[recursion](#functions-that-call-themselves), [generics](#functions-for-several-types), [behaviours](#behaviour-handed-to-a-function),
[open types](#a-type-left-open), [queries](#queries), [operators & loops](#operators-and-loops), [built-ins](#built-ins), [random](#random-draws)) ·
[5. Node & stub](#5-node-and-stub-code) · [6. Arrays & populations](#6-arrays-and-references) · [7. Nodes](#7-nodes) ·
[8. Worlds](#8-worlds) ([scripts](#scripts), [ports](#ports)) · [9. Interfaces](#9-interfaces) ·
[10. Exports & enums](#10-exports-enums-and-flag-sets) · [11. Views](#11-views) ([room](#room-from-a-source), [failure](#failure), [proofs](#proofs-and-lifetimes)) ·
[Form](#form) · [Documentation](#documentation) · [Diagnostics](#diagnostics)

## 1. Source and drawing

Names match `[A-Za-z_][A-Za-z_0-9]*` and distinguish case. Built-ins need no import.
Whitespace separates tokens. A newline before `(` or `[` starts a new value.
`//` ends at newline. Hex integers start with `0x`. Source and text are UTF-8; escape direction marks.

- A string gives a byte view `[u8]`, or a zero-terminated address when a raw module expects `ptr`.
- Single-line escapes: `\n`, `\r`, `\t`, `\0`, `\"`, `\\`, and Unicode scalars such as `\u{1F41F}`.
- A line ending in `"""` opens literal text. The closing `"""` starts a line after zero or more spaces; strip that many spaces from intervening lines and join with LF. Empty lines may stand bare.
- A single-quoted character is a bare integer (`'0'` is 48). Allow one printable ASCII character or `\n`, `\r`, `\t`, `\0`, `\'`, `\\`, `\u{0}`–`\u{7F}`. Multi-byte UTF-8 characters are refused. Convert to specify a width: `u8('0')`.

### Passes

A compute pass produces one value per element for the rest of this frame.

```puck
pass scaled: compute(777) {
  kernel(i: element_index) -> u32 { u32(i) * 2 }
}
```

- Count is a constant in `1..=4,194,240`; `i` is `i32` in `0..count`. Return a 32-bit or 64-bit number or vector.
- Later kernels, vertex shaders, or fragment shaders in the same module read `scaled[n]` if `n` is proved in range. Each instance owns its results; they never enter simulation state.
- Shaders may pass `scaled[n]` to `where T in any` (a vector fills `T` as one value). Passed blocks may read `shown` and earlier results. A void call may end a loop body or `if` arm, though the stage must still produce its output.
- Only a module's first graphics pass may set `clear`. Draw opaque passes first, then blended passes far to near (`blend = over` expects premultiplied colour; `blend = add` sums). See [drawing and blending](frame.md#3-what-a-shader-reads).
- A vertex stage takes `i: vertex_index` and optional `n: instance_index`, returning `position` or `(position, ink: float32x3, cell: u32)`. Fragment inputs match extra outputs by name, order, and type. Floats interpolate in perspective; integers come from the first vertex.
- A fragment stage returns `color0`, exits with `discard`, or (with `depth`) returns `(color0, position)` to push depth farther away. Both stages see `screen_size: float32x2` in pixels.

`shown` reads snapshots of local state or an [owner's exported state](#8-worlds), accepting members and proved indices.
For `let w = shown(walls[n])`, each member is read where used: fixed-point lanes become `float32`, booleans stay `bool`, and integers/flag sets through 32 bits become `i32` or `u32` by signedness.
Constants and table elements follow the same rules without `shown` for shader types. Shader tables hold at most 256 elements.
`shown(pos - eye)` subtracts matching `fixed64` scalars or vectors before conversion.
Compare occupant IDs with `shown_before` and `shown_now` to avoid interpolating across slot reuse.

`latest(field)` takes the current snapshot without interpolation. It stays constant during a shader run, so repeated reads are equal in proofs and struct `where` facts hold.
It keeps `fixed64`, `unit64`, `i64`, and `u64` lanes in their stored types (needing `shaderInt64`); e.g. `float32(latest(radius) * latest(zoom))` rounds and saturates before conversion.
Two sampled structs can be compared or passed to a function if every member keeps its stored type; use `latest(lights[i])` to pass mixed `u32x3`/`fixed64` together, and `shown` separately to interpolate fixed-point members.
Enum/optional values and their payloads come from one tick (`latest` by default) and convert identically in `match` or `if let`.

## 2. Migration

`puckc check` accepts a draft. Compose into the previous output directory to check `old` against the prior plan and layout.
Rename a field with `level: fixed64 = 0 from height`, or drop it with `retired total`. See [field lineage](layout.md#5-field-identity-and-lineage).

```puck
state {
  millilitres: u64 = 0
  retired litres
}
migrate { millilitres = u64(old.litres) * 1000 }
```

Read prior state through `old` (using old variant names). Assign each non-array field at most once; write array elements in place.
Unassigned fields keep [derived values or defaults](layout.md#7-zeroing-and-what-migrations-derive), even on early return.
Removing [`migrate`](plan.md#6-migration-programs) too soon lets older saves take those values silently.

## 3. Seats

All inputs bound to `seat pad` share one record type: a state struct without arrays that admits all zeros at rest, or an array of optional records for several players. See [device mappings](input.md#7-devices-and-players).

`seat pads from enter` also takes the players of the worlds that ask the exported function `enter` ([hand over](#ports)).

## 4. Values and control

### Types and literals

Types are `bool`, [integers](arithmetic.md#3-integers), [fixed-point numbers](arithmetic.md#2-fixed-point), structs, enums, and flag sets.
Floating-point code adds `float32`. Append `x2`, `x3`, or `x4` for vectors. Parentheses group or form vectors; brackets form arrays (including `[x]`).

- Suffix (`0.1fixed64`) preserves exact literal value; conversion (`fixed64(0.1)`) rounds. Otherwise the other operand or destination supplies the type across `+ - *`, `min`, `max`, `clamp`, `if` branches, and vector lanes.
- Compared with a stored fixed-point value, a constant is [what storing it gives](arithmetic.md#fixed-formulas); compared with a formula it is exact.
- Untyped integers default to `i32`. Decimals and vectors require a type, except decimals in shaders default to `float32`.
- Bare integer expressions evaluate before checking that the result fits. Width-dependent `~`, `wrap`, and `sat` need a typed operand (`wrap(5u8 - 6)`).
- In a [fixed-point formula](arithmetic.md#fixed-formulas), a decimal beside an integer defaults to `fixed64`. In a product expected to yield `fixed64`, a literal or integer paired with `unit64` takes `fixed64`.
- Integers convert implicitly to fixed-point if their inferred range fits, and to `float32` within ±2²⁴ (wider integers need `float32(...)`). Integer quotients require explicit conversion; bare integer division in fixed/float context must be exact (`8 / 2` is 4; write `7.0 / 2` for 3.5).

An untyped `const` stores its parenthesized expression and types at each use (`const third = 1.0 / 3` stays exact).
It may contain literals, `bits(T)`, other untyped constants, `+ - * / % << >> & | ^`, `min`, `max`, `abs`, and `clamp`.
If its formula names typed constants of one type and no lone bare number, it takes that type (`const in_page = page - 1` is `u64` if `page: u64`).

### Ranges

A declared range sets constant limits on an integer or fixed-point state field, member, array element, parameter, result, or local (`speed: fixed64x3 in -300..=300` applies per lane).
In types, loops, and slices, `a..b` excludes `b` and `a..=b` includes it. Ranges must be nonempty; omitted ends use lane limits.
An integer result's upper bound may be a parameter of the same type (`-> T in 0..b`), or for `u64` a view's length (`u64 in 0..length(items)?`).

- The checker proves writes, arguments, and returns fit after [rounding](arithmetic.md#1-notation) unless code handles [failure](#failure).
- Read-only views accept narrower element ranges; writable views and references require identical ranges. Atomics, `load`, and `store` use unrestricted words. Raw/foreign code must preserve declared ranges.
- Fixed-point `sqrt` needs a nonnegative input. Divisors must be nonzero, shifts valid, and [integer results](arithmetic.md#3-integers) in range. Only `unit64` allows wrapping fixed-point sums and differences.

#### How the checker infers ranges

With `state { lit: u32 in 0..=24 }`, `lit = lit - 1` fails because its range is `-1..=23`. Guard it (or use `sat` only if clamping is intended):

```puck
tick { if lit >= 1 { lit = lit - 1 } }
```

In a function taking `own: &State`, loops track locals or a tick's own field, not `own.lit`. Accumulate locally and write once:

```puck
fn recount(own: &State) {
  var found: u32 in 0..=24 = 0
  for i in 0..24 { found += 1 }
  own.lit = found
}
```

A range has two inclusive ends and may exclude zero. Vectors share one range across lanes.
[Fixed-point formulas](arithmetic.md#fixed-formulas) stay exact until a rounding point, which rounds both ends.

| Expression | Inferred range |
|---|---|
| literal | itself |
| name | last assigned or declared range |
| field, member, element, call result | declared or type range (parameter bounds follow argument ranges) |
| `a + b`, `a - b`, `a * b`, `a << n`, `a >> n`, `a / b` | min..max across the four endpoint pairs |
| `a / b` (`b` spans but excludes 0) | integer magnitude ≤ `|a|` (≥0 if `a ≥ 0`); fixed-point takes type range |
| `a % b` | zero or sign of `a`, magnitude ≤ `|a|` and `< max|b|` |
| `a & b` | `0..=upper` of nonnegative operand (smaller if both) |
| `a \| b`, `a ^ b` (both ≥ 0) | `0..=(smallest 2ⁿ - 1 ≥ both)` |
| `min`, `max`, `clamp(x, a, b)` | endpoint-wise; `clamp` as `min(max(x, a), b)` |
| `abs(a)` | distance from zero |
| `if c then a else b` | union of branch ranges under each condition |
| conversion, `floor`, `round`, `raw` | converted endpoints |
| `wrap`, `sat` | unchanged if in range; else type range (`wrap`) or clamped ends (`sat`) |
| `x * x` | never `< 0` for name `x` or fixed-point polynomial of names, literals, `+ - *`, `abs`, `min`, `max`, `clamp` |
| `a + (b - a) * t` (fixed, `a` name, `t` in `0..=1`) | union of ranges of `a` and `b` |

Other expressions take their type's range.

- **Conditions:** Hold inside branches, `while` bodies, and after an exiting `if` branch. Merges keep common facts; empty ranges mark unreachable code. `<`/`>`/`<=`/`>=`/`==`/`!=` narrow names (and exclude 0). `and`/`or`/`not` propagate; `all` true and `any` false bound every vector lane. Unsigned `b <= a` proves `a - b >= 0`; `b < a` proves `a - b >= 1`. Comparing `a - b` or `abs(a - b)` bounds both directions (per lane for vectors). Linear sums of names × constants hold with any added constant (`y * 16 + x + 1 < 256` proves `v[y * 16 + x + 1]`). For `n >= 0` and constant `k`, comparing `n % k` bounds `n`. Facts learned on an immutable `let` propagate to its immutable inputs and copied place until written.
- **Writes:** Assignment invalidates a name. Repeated reads of the same memory path (`own.coins`, `v[i]`, `v[y * 16 + x]`) count as one name until a conflicting store, writable call, or index write. Distinct members and provably disjoint indices (`w[i + 16]` vs `w[i]`) preserve facts. Raw modules keep no repeated-read facts because other threads may write.
- **Loops:** In `for i in a..b`, `i` spans `low(a)..high(b)`. Entry clears assigned names unless they only count (`n = n + e`, `n = e + n`, `n = n - e`, `e` not referencing `n`, including value-struct members like `sum.n += 1`). With at most `N` iterations changing by `s`, `n` shifts by at most `(N - 1) * s` at body entry and `N * s` at exit (multiplying for nested loops). A fixed-point `n` that could pass an end of its type on the way [stops there](arithmetic.md#2-fixed-point) at that step; then it shifts by at most what the last steps, however many, add up to. An integer gaining ≤ 1 per `for` iteration keeps its bound relative to the counter (`to[n]` and post-loop `to[0..n]` pass if `to[i]` holds).
- **Polynomials:** For fixed-point formulas with repeated names, the checker intersects the interval above with Bernstein coefficient bounds (degree ≤ 15 per name, product of `degree + 1` ≤ 1,024). Sums, differences, negations, products, and constant divisions expand; other subexpressions (except identical pure parts without `if`/calls) become single variables. Vectors count as one variable; `let` rounds and starts fresh. Up to four `min`/`max` with constants fold when ranges keep one side winning.

The compiler may prove more to accept or optimize programs; refusals must follow from the rules above or a missing proof.

### Bindings and calls

Module declarations are visible throughout the module. Names are distinct, except a local/parameter may share a function's name (call before `(`, value elsewhere). Only `fn(...)` parameters are called as values.
Functions cannot read state fields or inputs by name and may reuse those names; ticks, migrations, and passes reserve them.

- `let` binds once; `var` reassigns. Every path assigns before reading. `let (s, c) = pair` evaluates once and unpacks lanes/members (`_` skips). `let _ = f()` discards any result, including `T?`.
- An untyped `let` (no `else`) of `+ - *` and unary `-` over one integer type `T` whose result may overflow `T` is a deferred binding: computed once where defined, evaluated with exact width (or `wrap`) at each read, and exact in comparisons (e.g. `let d = n - 9` has type `u32` and `d < 0` sees down to −9). Typed `let` or `else` evaluates eagerly.
- Compound assignments (`+=`, `-=`, `*=`, `/=`) evaluate the place once, read it, then evaluate the RHS; they yield no value.
  `wrap(x += e)` and `sat(x += e)` are statements too: they store what `x = wrap(x + e)` and `x = sat(x + e)` do, as in `sat(node.worlds[by].children += 1)`.
- Name struct members and call arguments. They are worked out as they are written. In the order of the declaration a call reads the same everywhere, so another order is refused (`T033`), and `puckc check --fix` puts it right. Where a call of a function would pass another value on the way, the order says what comes first, and it stands: `Part(was = r.names(), key = r.string())`. `positional fn` and variadic foreign functions take unnamed args, a block too: `repeat(3, (i) { ... })`. Built-ins are positional except `atomic_compare_exchange`, `add_carry`, `sub_borrow`, `cpuid`, and SHA steps. Type arguments come first and take no name.
- A `positional struct` takes unnamed members in order (trailing defaults optional). In typed contexts, two or more values in parentheses form one (one unnamed value `Spelling(p)` reads at address `p`, so a `positional struct` needs ≥2 members or a non-`ptr` first member, `T010`).

  ```puck
  positional struct Spelling { text: [u8] op: Op form: Form gives: Gives = .both }
  const spellings: [Spelling] = [
    ("add", .add, .two),
    ("shl", .shl, .shift, .carry),
    Spelling("not", .not, .one, .nothing)
  ]
  ```
- `x.f(...)` calls `f` of the module that declares the struct or enum type of `x`, with `x` as its first argument. `orders.push(order)` is `Queues.push(to = &orders, item = order)`: the same call, code, facts and price. No other module is searched, that one needs no `import`, and only in it can `f` be private (`N010`).
  - For a first `&T`, `x` is a place that can be changed (`N011`, `T026`). In a tick, `state.f(...)` hands over `&state`.
  - Name the other arguments as in every call. One alone needs no name, also a block: `hold.each((it) { ... })`.
  - Where a member of `x` has the name of `f`, write `Module.f(...)` (`N008`). Modules, `host`, populations, scripts and inputs before a dot keep their own words.

  ```puck
  module Orders
  export struct Order { price: u32 count: u32 }
  export fn total(of: Order) -> u64 { return u64(of.price) * of.count }
  export fn add(to: &Order, count: u32) { to.count = sat(to.count + count) }

  module Shop
  import Orders
  fn doubled(order: &Orders.Order) -> u64 {
    order.add(order.count)
    return order.total()
  }
  ```
- A `let` made under a condition says later which way it went. After `let next = if at < n then s[at] else 0`, a `next` that is not 0 says that `at < n`, as `last` does after `let last = at >= n`, until a name in the condition may be written.
- Functions use `return` (a call may end a block). Shader stages end with their value.

### Facts

A `where` after a function header states relations across parameters and `result`:

```puck
fn left(bag: u32, taken: u32) -> u32 where taken <= bag { return bag - taken }
fn part(v: [u8], start: u64, count: u64) -> [u8] where start + count <= length(v) {
  return v[start..start + count]
}
fn half(n: u32 in 1..) -> u32 where result < n { return n / 2 }
```

- Callers must prove parameter facts (`R020`) or take `else` (shaders have no `else`). Facts hold in the callee body. `result` facts are proved at each `return` and known after calls (for `T?`, when present). `-> u32 in 0..n` means `result < n`.
- Facts compare linear combinations of integers/fixed-point up to 64 bits and view lengths with `< <= == >= >`, joined by `and`. `all(least <= greatest)` compares vector lanes (`T047`). Unsatisfiable `where` clauses are refused (`T047`).
- Structs take `where` after `}` (e.g. `struct Span { low: i32 = 0 high: i32 = 0 } where low <= high`). Facts are proved on construction and member writes, known on reads (`R021`), and must hold for defaults (including zero in `stack`). Update coupled members together: `s = Span(low = a, high = b)`.
- Seats, ports, questions, and answers validate struct facts on arrival before `tick`. After an edit tightens a struct's `where` in `state`, `puckc run` resets failing members to defaults; player plans require `migrate` (`LAY08`).
- Facts are part of the signature. External/foreign/question-entry functions cannot have them. Type constraints (`where T in ...`) come first in their own `where`.

State-level `where` holds across fields of `state`:

```puck
state {
  vault: u32 in 0..=10000 = 10000
  escrow: u32 in 0..=10000 = 0
  purse: u32 in 0..=10000 = 0
} where vault + escrow + purse == 10000

export fn lock(own: &State, pay: u32 in 0..=10000) -> bool {
  if pay > own.vault or pay > 10000 - own.escrow { return false }
  own.vault = own.vault - pay
  own.escrow = own.escrow + pay
  return true
}
```

- Defaults must satisfy state facts (`R021`). Known at entry to `begin`, `tick`, and `&State` functions (and after `&State` calls); proved at their exit, each `return`, `migrate` exit, and before passing `&State` (`R021`).
- Exact integer updates (`own.vault = own.vault - pay`) shift known sums; `sat`, `wrap`, fixed-point writes, and loops writing a referenced field drop the fact. Branches preserve it if both exit with it. Scripts must update such fields via `&State` functions. `raw` modules forbid state facts (`T047`).

### Functions that call themselves

Recursive functions (direct or mutual) declare their depth in the header:

```puck
fn total(of: [Node], at: u32) -> u64 depth 64 bound 4096 {
  if at == 0 { return 0 }
  let n = of[at] else { return 0 }
  return wrap(total(of = of, at = n.left) + n.value + total(of = of, at = n.right))
}

fn best(own: u32, other: u32, left: u32 in 0..=4) -> i32 in -1000..=1000 depth left + 1 {
  if left == 0 { return 0 }
  var top: i32 in -1000..=1000 = -1000
  for i in 0..9 {
    let move = 1u32 << i
    if (own | other) & move != 0 { continue }
    top = max(top, -best(own = other, other = own | move, left = left - 1))
  }
  return top
}
```

- `depth N` (1..=65,536) caps simultaneous open calls (including the root); `bound N` caps total calls per top-level call.
- A formula depth (sum of parameters, constants, and view lengths, always ≥ 1) proves strict decrease on each recursive call (`E004`) with no runtime counter. `bound` may be omitted when depth implies ≤ 2³² − 1 calls (`E017`). `bound` alone sets `depth` to the same value.
- Exceeding a limit takes `else`, or faults naming the cycle (`Trees: total -> total: more than 64 calls deep (\`depth 64\`)`).
- Every cycle must pass a `depth` declaration; numeric members share one counter and declare matching numbers. Recursive calls may pass refs, views, `&State`, open types, and existing block parameters, but cannot create new blocks. Scripts and shaders (`E003`, SPIR-V forbids recursion) cannot recurse.

### Functions for several types

A `where` clause picks a type group checked at the definition:

```puck
fn ceil_divide(a: T, b: T in 1..) -> T where T in integer {
  let q = a / b
  return if a % b > 0 then wrap(q + 1) else q
}
```

| Group | Types |
|---|---|
| `unsigned` | `u8`, `u16`, `u32`, `u64`, `u128`, `u256` |
| `signed` | `i8`, `i16`, `i32`, `i64`, `i128`, `i256` |
| `integer` | `unsigned` and `signed` |
| `fractional` | `fixed64`, `unit64`, `float32` |
| `number` | `integer` and `fractional` |
| explicit list | e.g. `where T in u32, u64` |
| `any` | [every value type](#a-type-left-open) |
| `zeroed` | `any` types whose all-zero bytes are valid ([`room`](#room-from-a-source)) |

- `fractional`/`number` drop `float32` if a `T` parameter declares a range. Groups drop `u256`/`i256` when the function uses vectors of `T`.
- Calls pick `T` from arguments (must agree, `T001`), then expected result, then bare literals (decimal rules out integers; bare numbers pick `fixed64` over `unit64`; plain calls with only bare numbers need an expected type). Ticks, migrations, examples, and constants exclude `float32`; `property` runs each type except `float32`.
- Type queries/maps: `bits(T)` yields bit width as a bare integer (usable in ranges).

`greatest(T)` and `least(T)` yield type bounds (integer bounds act like literals, taking `T` alone and giving `~`, `wrap`, and `sat` width). `unsigned(T)` and `signed(T)` preserve width; `wide(T)` doubles it; `unit(T)` maps fixed-point to `unit64` and preserves `float32`.

**Lanes.** `N in 1..=4` covers scalars (`N = 1`) and vectors (`N = 2..4`): `TxN`, `fixed64xN`, `unit(T)xN`.

```puck
fn mix(a: TxN, b: TxN, t: T) -> TxN where T in fractional, N in 1..=4 {
  let f = clamp(t, 0, 1)
  return a * (1 - f) + b * f
}
```

Arguments and expected result determine `N` (arguments must agree); inside, `N` is a bare integer.
Structs may leave only `N` open (`struct Box { least: fixed64xN greatest: fixed64xN } where N in 2..=3`, written `Box(3)`).
Shader overloads may have their own lanes (`fn unit(v: float32xN) -> float32xN? where N in 2..=4`).
Only modules whose [bodies travel](plan.md#1-products-and-their-keys) may export generic functions.

### Behaviour handed to a function

A parameter of type `fn(...)` is a compile-time callback:

```puck
fn each(count: u32 in 0..=9, do: fn(i: u32 in 0..9)) { for i in 0..count { do(i = i) } }

fn total(count: u32 in 0..=9) -> u32 {
  var sum: u32 = 0
  each(count = count, do = (i) { sum = wrap(sum + i) })
  return sum
}
```

- Pass a block `(i) { ... }` (`_` ignores a param), a function name (must accept full param ranges and return within result range), or another `fn(...)` parameter. Callers must prove any facts the callee requires (`T046`).
- Blocks read and write enclosing scope. Because a block may run 0..many times, variables it writes drop back to declared ranges afterwards; check limits inside (`if n < most { n += 1 }`). Multiple blocks in one call must stay valid in any order.
- Last expression is the block's value (in every arm of a trailing `if`). No `return`, `break`, or `continue` (`T044`). Calls whose blocks write enclosing vars stand alone like `&State` calls and cannot mix with `&State` (`T036`).
- Compile-time only: cannot be stored or returned (`T045`). Each call specializes (including in shaders and across modules whose [bodies travel](plan.md#1-products-and-their-keys); forbidden in `raw` exports). Blocks can read structs with arrays in place; pass indices for views.
- `property` and `example` call with blocks normally; timing comes from `workload` blocks.

### A type left open

`where T in any` accepts any value type without knowing its members, order, or size (`T049`):

```puck
export fn find_index(items: [T], predicate: fn(it: T) -> bool) -> u32? where T in any {
  for i in 0..length(items) { if predicate(it = items[i]) { return i } }
  return none
}

let slot = Views.find_index(items = units, predicate = (it) { it.owner == 0 }) else { return }
```

- Allowed ops on `T`: move, store, return, pass, `==`/`!=`, and [`hash`](#built-ins). Pass behaviour for ordering/fields and `room: &[T]` for storage.
- `T` covers numbers, vectors, `bool`, enums, member IDs, views, and structs of these (no structs with arrays, `T011`).
- A view or a struct that holds one stands for `T` where values are only moved: `Views.find(items = parts, predicate = (it) { it.key == key })`, `Lists.List([u8])`. A function that compares or hashes `T`, itself or in what it calls, refuses it (`T011`), since that would ask about addresses. What a list or a map keeps has to live as long as its room ([`E011`](#proofs-and-lifetimes)).
- Arguments infer `T` (container elements first, then values, then expected result; bare numbers say nothing, `T041`). A type that only the result has comes from the place that takes it: with `fn zeros(w: &Work, count: u64) -> &[T] where T in zeroed`, `s.parts = w.zeros(n)` and `let x: &[Part] = w.zeros(n)`. A place without a type of its own refuses it (`T041`): write the type on the name.
- `where T in zeroed` restricts to types where all-zero bytes are valid, enabling [`room`](#room-from-a-source) (`any` cannot make `room` or pass `T` to `zeroed`, `T011`/`T049`).
- Only results may be `T?` in `any`/`zeroed` functions (structs may hold `T?`, unreadable generically).
- Checked once at definition; `property` instantiates `T = u32`. Multiple type params (`where K in any, V in any`) resolve independently (only [facts](#facts) may accompany them). Identical memory layouts share one compiled copy (including shaders).
- Generic structs (`export struct Queue { items: [T; 32] ... } where T in any`) work as ordinary state/save/export types (`Queue(Order)`). `raw` modules cannot export open-type functions.

### A match as a value

Outside constants and shaders (`E002`), `match` yields the last expression of the chosen arm (`T022`), also as an argument, or an arm may leave via `return`/`break`/`continue` when the `match` is the whole statement value:

```puck
let price = match kind { worker { 3 } spear { 5 } bow { 9 } }
return match shape {
  dot { 1 }
  square(n) {
    let side = min(n, 1000)
    side * side
  }
}
```

### Queries

`count`, `sum`, `any`, `all`, `min`, and `max` fold a loop (range, array, view, or population) with optional `where` and block:

```puck
let moored = count(for b in boats where b.moored)
let tonnage = sum(for b in boats where b.moored { b.cargo })
let alert = any(for b in boats where b.distress)
let open = all(for d in depths { d >= 4 })
let deepest = max(for (id, b) in boats where not b.moored { b.draft }) else 0
```

- Without a block, the step value is the loop item (`sum(for i in 0..8)` is 28).
- `count` yields `u32` up to max steps and takes no block (`T018`). `any` defaults `false`, `all` defaults `true` (and requires a block). `sum` requires the max-step total to fit its element type (`R001`). `min`/`max` yield `T?` (`none` if empty).
- `where` facts hold inside the block. Queries are forbidden in constants and shaders (`E002`).

### Operators and loops

Precedence (low to high): `or`, `and`, `not`, comparisons (`== != < <= > >=`), `|`, `^`, `&`, `<< >>`, `+ -`, `* / %`, unary `- ~`.
Comparisons do not chain. Parenthesize `and` inside `or` and mixed bitwise/arithmetic operators. `and`, `or`, and `if c then a else b` short-circuit.

**Exact width.** In comparisons, indices, slice ends, before `else`, and into a place, `+ - * / % & >>`, unary `-`, `sum`, `min`, `max`, `clamp`, `abs`, and `if` evaluate exactly up to 128 bits (256 bits in a [256-bit](#integers-of-256-bits) place/operand). Shaders lack exact width, though places still accept any single integer proved to fit.

- A **place** is a return, argument, member, assignment target, `let`/`var`/`const`, constant element, typed vector lane, or typed loop-counter bound. Only the final result must fit (`heat = max(heat - 180, 0)` works for `u8`); unproven results take `else` or fail `R001`. Call results use their declared type.
- Untyped `let`/`var` takes the operand type (or the wider enclosing type for mixed operands, `if` arms, `min`/`max`/`clamp`; incompatible pairs like `u32`/`i32` need conversion, `T001`). Shift counts accept any integer type without changing the shifted type.
- Comparisons and `else` bounds evaluate `+ - *` and parentheses up to 512 bits (`R001` beyond), comparing incompatible integer types by value (`a * b < c * d`).
`sat` saturates the single direct op (`+ - *`, `sum`, unary `-`, `abs`, conversions, `round`, `floor`) to type bounds; operands must fit.
`wrap` truncates only its result to the place's bit width (or widest operand type). Inner math is exact unless wrapped or converted again (`wrap(wrap(a + b) / 2)`). Shaders, vectors, and `unit64` wrap after each `+ - *`.
`sat`, `~`, `<<`, and a `wrap` that is not itself what a place takes work in the type of their operands, and the result becomes no wider by itself (`T050`): not in a place, beside a wider operand, or in a comparison, also through an untyped `let`. Widen an operand (`wrap(u64(a) * b) / c`) or name the narrow type (`u64(wrap(a * b))`, `let p: u32 = wrap(a * b)`). A value proved to fit, or one that is the same in the wider type (`sat(a - b)` of unsigned numbers, `wrap(a * b) & 255`), still widens.

`for i in a..b` counts up in endpoint type (default `u32`, or `i32` if either is negative).
`for d in depths` reads elements of an array, view, or constant table (its rows too, with their texts and tuples: `for row in keywords { if row.text == text ... }`) identically to `for i in 0..length(depths)` with `let d = depths[i]` (read-only value, `T048`; count manually to write or iterate structs with arrays).
`while c bound N` checks before each iteration; only node code permits `while c unbounded`.
`bound N` (max 2³² − 1) is required only when a loop could exceed 2³² − 1 iterations; exceeding faults, or exits via `bound 64 else { return none }`.

#### Integers of 256 bits

`u256` and `i256` support standard operators, built-ins, and conversions only when explicitly requested (`let n: u256 = a * b`); smaller expressions never widen to 256 bits automatically. `mul_wide` on 128-bit integers returns `u256` or `i256`.
They have no vectors, shaders, loop counters, enum backing types, or `where` facts.

### Built-ins

Type names convert values. A vector type given one scalar broadcasts it once (`fixed64x3(r)`, `u32xN(seed)`); calls never broadcast implicitly.
See [arithmetic](arithmetic.md) for numeric built-ins including [`unit_vector`](arithmetic.md#vectors).
`mul_wide` takes two 64-bit or 128-bit integers. `add_carry` and `sub_borrow` take `a`, `b`, and bool `carry`/`borrow`, returning `(sum, carry)` or `(difference, borrow)`.

`hash(x)` returns a deterministic `u64` for any [`any`](#a-type-left-open) type (ignoring struct padding; `hash(x, seed)` starts from `seed`, default 0). [`Hashes`](../src/std/hashing/hashes.puck) of std has the algorithm, also for texts, and needs no import. Do not use for cryptographic proofs (use `Sha256`). Unavailable in shaders (`E003`).
`Maps` orders iteration by insertion order, never by hash.

`clamp(x)` uses the destination's inclusive lane bounds (or type limits; parameter/view-length bounds require nonemptiness proof).
For scalars, `sum(e)` means `(e)` and `all(c)`/`any(c)` mean `(c)` before typing/bounds/rounding; module declarations shadow them.
`v[k]` reads lane `k` of a vector, where `k` is proved below the count of lanes (`R005`) or `else` follows; a lane is written by its name (`v.x = 3`, `N011`).
For vectors, `sum(v)` adds lanes exactly inside fixed-point formulas (`sum(a * b)` rounds once).
`==`/`!=` compare all lanes or struct members (broadcasting scalars like `v != 0`); ordered comparisons require `all(a <= b)` or `any(a <= b)`.

Constant tables support nested lists, fixed-length byte strings (`"WASD"`), comprehensions (`[for y in 0..3 { ... }]`), and block values (last expression on each path yields the value; outside constants, blocks have no value, `S001`, and untyped constants forbid blocks, `T022`):

```puck
const squares: [u32; 4] = [for i in 0..4 {
  let p = primes[i]
  p * p
}]
const largest: u32 = {
  var most: u32 = 0
  for i in 0..4 { most = max(most, primes[i]) }
  most
}
```

- `cave[y][x]` indexes in shaders too; `cave[y]` gives a row view.
- Unsized constant tables infer length (`const rails: [Rail] = [...]`, then `length(rails)` acts as a literal); private tables may omit element type (`const all = [3, 5, 9]` is `[i32; 3]`).
- Constants may hold text (`const greeting = "hello"`, `text: [u8]` table members). Two views of equal element type (no padding, floats, or nested views, `T011`) compare by length and bytes, in place up to 32 bytes of a known length and else by `Views.equal` of std, which needs no `import` (`keywords[i].text == w`; mismatched fixed lengths fail `R011`). Early-exit loops matching table text dispatch by length and first 8 bytes.
- A member `[T]` of a constant's struct takes a list of numbers or payload-free enums, of any length per row: `Recipe(name = "bread", needs = [.flour, .water])` for `struct Recipe { name: [u8] needs: [Item] }`. `recipes[i].needs` is a view.
- Constants may call local simulation functions and imports with [traveling bodies](plan.md#1-products-and-their-keys) (4,194,304 steps per call), passing constant tables as views or blocks. See [Angles](../src/std/maths/angles.puck).

Shader functions run lane-wise: `sqrt` (0 below 0), `fract`, `smoothstep(from, to, x)`, `pow(x, y)` (`x >= 0`), `exp`, `sin_turns`, `cos_turns`, `angle_turns` (device rounding, angles in turns), and saturating `floor`/`round` returning `i32`/`u32`.
A floating-point overload immediately follows its fixed-point function with identical names and `float32` replacing fixed-point types.

### Random draws

`random sea` declares a stateless [Philox4x32-10](arithmetic.md#4-random-draws) source addressed by world, instance, source, block, tick, and draw index.

```puck
random sea
random land timeless
random spray from foam
state { die: u32 = 1 }
tick { die = Chance.below(draw = next_random(sea), n = 6) + 1 }
```

`next_random(sea)` returns a uniform `u32`, counting from 0 per run of `begin`, `tick`, or script.
`random_at(sea, j)` takes index `j` in `0..=4294967295`. `timeless` sources omit tick and block, allow only `random_at` with any `u64`, and give identical words in every tick.

- Each source uses only `next_random` or `random_at` (`T042`). Draws appear only in `begin`, `tick`, and [scripts](#scripts) (`E005`), never `migrate`. Rename with `from` (oldest name first) to keep draws stable.
- Checker refuses colliding `random_at` indices in one block or repeating indices in a loop (`R019`), analyzing linear combinations of constants and `for` counters (ignoring conditions; block params count as loop counters).
- Four words share a block when indexed `4 * x + k` (`k in 0..4`) or four sequential `next_random` draws. In examples/properties, `begin` draws at tick 1 and `tick` calls draw at ticks 1, 2, 3, ...

## 5. Node and stub code

`ptr` expressions require a `raw module` (including implicit conversions from refs or `Host`, address math, derefs, `address`, `cell`, `view_from_pointer`, `foreign`, and `platform`).
Node entries must list all transitive raw modules and platform implementations in `takes`. Worlds forbid raw modules.

### Memory and processors

- `ptr` converts to/from `u64`; `null` is 0. `p + n` and `p - n` move by `n` bytes (any integer type). `stack(64)` allocates a zeroed buffer (1 MiB max each; entire x86-64 frame must fit signed 32-bit bytes).
- `Seat(p)` views struct at `p`; `address(w.name)` takes member address; `size(Seat)` returns [layout byte size](layout.md#2-sizes-and-alignment); `cell context` accesses [data cells](abi.md#7-the-data-import-cell).
- `atomic_exchange(u64, p, x)`, `atomic_add(u32, p, x)`, and `atomic_compare_exchange(u64, at = p, expected = e, value = x)` follow [PIR atomics](pir.md#34-words-that-threads-share).
- `u32x4` loads/stores 16 unaligned little-endian bytes; operators and `bswap` are lane-wise.
- CPU `u64x4` supports load/store, `+`, `^`, `&`, `|`, `~`, constant shifts, permutes, broadcast, integer casts, `clamp`, and `*` (both inputs proved `< 2³²` per lane). Calls using `u64x4` must inline.
Guard `cpuid`, `xcr0`, and SHA steps with [feature checks](pir.md#36-steps-not-every-processor-has) and host calls with the [HostTable check](abi.md#5-the-hosttable-v1). `layout(Gamepads.Gamepad)` yields the 32-byte seat layout hash.

### Foreign calls

`entry` takes Windows PEB or Linux `argc` address and returns the exit code.
`foreign win64` / `foreign sysv` blocks with a library declare imports (supporting `as "symbol"`, `version "GLIBC_2.34"`, trailing `...` for scalars/bools/pointers). Only programs, platform impls, and library importers declare fixed conventions or call `host.sym`.
Without a library, pass target first as `at = p` (`at` reserved). `foreign c` uses platform C convention; `foreign puck` uses mapped export convention. `address(f)` gives local address or inbound thunk. Match scalars exactly. See [ABI §2](abi.md).

## 6. Arrays and references

State arrays `[T; N]` may nest and hold structs; arrays and structs containing them stay in place. Maps use `[[u8; wide]; tall]`, indexed `map[y][x]`.

- Defaults initialize members (else zero; ranges excluding zero need defaults). Initializers omit defaulted members; state omits initialized fields. `stack` requires zero-compatible types.
- A member that is a view may have the empty default, `struct Part { key: [u8] bare: [u8] = "" was: [[u8]] = [] }`, so that `Part(key = r.string())` names only what differs. Any other default is refused (`A004`), as it would lie nowhere.
- Array-free element types accept full `N`-element table literals (rows of `u8` accept exact-length strings), single-value fills (`stock: [u8; 3] = 5`), or constant table names.
- Assignment copies arrays, populations (with IDs), fixed-length views, and structs containing arrays (embedded views forbid copying). Equality also forbids floats, vectors, addresses, and padding.
- `camps[i] = Camp(gold = 9)` resets an array-holding struct in place (stopping its scripts, invalidating its population IDs; RHS evaluates before writes). Single values fill arrays (`grid = 0`).
- `own = State()` (or `state = State(...)` in `tick`/`begin`/scripts) resets the whole state without re-running `begin`; scripts stop (a self-resetting script stops at its next `wait`) and populations empty.
- Parameters `w: World` / `w: &World` (and blocks) pass array-holding structs by address without copying. Ticks may pass state structs by ref only if they contain an array or live in one (`&cars[i]`). Raw-module refs require node effect.
- Across modules use `&Seat` for exported structs and `ptr` for private ones (including `&State`). See [worlds](#8-worlds) and [lifetimes](#proofs-and-lifetimes).

### Populations

`flock: [Sheep; ..=200]` stores up to 200 live `Sheep` (starts empty):

| Form | Meaning |
|---|---|
| `flock.Id` | opaque handle type for fields, params, structs, answers |
| `flock.add(s)` | `flock.Id?` (`none` if full; bare statement drops result, or asserts room in `example`) |
| `flock.remove(id)` | `bool`, whether it was live |
| `flock.clear()` | removes all |
| `flock.count` | live count |
| `flock[id]`, `&flock[id]` | member, or fails via `else`/`if let` if gone |
| `for sheep in flock` | iterate live members |
| `for (id, sheep) in &flock` | iterate with ID for mutation |

- `property(of: flock, id: flock.Id)` (or `&flock`) generates populations and IDs (`[none, Sheep(...)]` shows empty slots).
- IDs are unique per member per instance forever (even after slot reuse). Default is `none`; `id.slot` is proved `< capacity` (`beyond[id.slot]` needs no `else`). Only `add` and loops produce IDs.
- In passes, `if let s = shown(flock[n])` reads slot `n` if live; interpolation tracks the same member only.
- `add` picks the lowest free slot; loops walk in slot order over members alive at entry (ignoring newly added ones), paying per live member plus 1 word per 64 slots. Removal invalidates all member refs of that population (`E014`).
- Members may have [scripts](#scripts), hold arrays (making them non-copyable refs invalidated by removal or owner-input calls), and hold nested populations (one level deep, no scripts in inner members, `T048`).
- Structs in state may hold populations (`Camp.army.Id`, `of: &Camp.army`; non-copyable whole, reset via `camps[i] = Camp()`; members may have scripts). Local populations (`var units: [Unit; ..=8]`) live on the stack with private ID type and no scripts (`T048`).
- Functions accept populations by field name (`of: flock`, `of: &flock`). Handed blocks cannot add/remove in passed populations (`T036`).
- Max capacity is 131,072 (no views inside members). Each slot serves 4,294,967,295 members before retiring. IDs are world-local (`Pond.fish.Id`); cross-world questions zero them.
- Edits may rename (`from`), grow, and change elements (shrinking fails if live members exist beyond the new cap). In `migrate`, populations support `add`/`remove`/`&flock[id]` and whole-population moves (`camp.army = old.army`).

## 7. Nodes

A [node](../src/node/scheduler.puck) declares `os` (`windows`/`linux`), an `entry` instance exporting [`run`](abi.md#entry-points) (optional second param `&State`), and module instances without inputs, ticks, or passes.
`worlds` caps concurrent worlds; `retiring` caps retiring plans. Declare [pools](budget.md#5-node-pools-and-admission) for `code`, `gpu`, `scratch`, `staging`, and `worlds`.

## 8. Worlds

Worlds and nodes share a namespace. A world declares a tick rate dividing 50,400, seats, module instances, and a [budget](budget.md).
Bind inputs by name; give repeated instances distinct names; rename with `from` to preserve state.
`begin` and `tick` see state, inputs, and constants; writes persist immediately. See [tick order](plan.md#4-one-tick-in-order).

- **Owner inputs:** `input keys: Keys` binds an earlier instance (`export state` allows direct reads and `shown(keys.key)`). Owner calls supply `&State` implicitly, run immediately, and cannot return views. In the owner's tick, `&state` calls must stand alone as statement/condition/RHS and expire prior state-field proofs.
- **Number inputs:** `input speed: fixed64 in 0..=10 = 1.5` can be overridden with a literal/exported constant in the world declaration (required if no default). Allows numbers, vectors, bools, and payload-free enums. Checking uses the full declared range (lengths/ranges/constants cannot depend on it).

### Scripts

A `script` is module code that suspends across ticks:

```puck
script knock(at: u32 in 0..4) {
  open[at] = true
  wait 2 seconds
  open[at] = false
  wait until far
  shut = sat(shut + 1)
}
tick { if pressed and not knock.running { knock(at = 2) } }
```

- `where` clauses are proved at start and known until the first `wait` (pre-edit scripts breaking a tightened `where` do not start).
- `wait n` suspends `n` ticks (`n >= 1`); `wait n seconds` rounds to nearest ticks (≥ 1; 60 Hz in examples). `wait until c` tests starting next tick.
- `knock(at = 2)` (or `own.knock(...)` in `&State` fn) schedules start after this tick's `tick` block (or next tick if started later). Restarting resets it. `begin` may start scripts.
- Due scripts run after `tick` (even on early return) in declaration order. `knock.stop()` stops externally; `return` stops internally. Scripts cannot start/stop themselves except population-member scripts (`E016`).
- `knock.running` works anywhere; `knock.ticks_left` works outside functions. Passes read `shown(knock.running)` and `shown(knock.ticks_left)`.
- A returning script (`script knock(...) -> bool`) must return on every path (`A007`); `knock.answer` is `none` until return, then holds the result until restart or `stop()`.
- **`until`:** `until c { ... } else { ... }` (or `until 3 seconds { ... }`) checks at entry and each tick waiting inside, exits from nested loops/branches into `else` on end, and skips `else` on normal completion. Outer `until` wins; condition locals need types (`A013`); `ticks_left` is 1 while waiting inside; script-only (`E015`).
- **Per-struct scripts:** First param `car: &Car` gives each `Car` in a state array its own script (`cars[i].ride(to = 3)`, `cars[i].ride.ticks_left`). Runs in array order; each draws its own `next_random`. Overwriting `cars[i] = Car()` stops it; copying carries progress. Cannot live in optionals/enums or cross worlds.
- **Per-member scripts:** Members of a population may declare `script graze(id: flock.Id, sheep: &Sheep, ...)` (optional ID first if all live in `flock`). Starting/stopping a dead ID is a no-op (`running == false`, `ticks_left == 0`). Removal kills the script (if self-removed, runs to next `wait`/end without member, `E014`). Runs in slot order for due members; new/restarted ones begin next tick. Uses a 1-word-per-64-slots earliest-due bitmap to skip time-waiting slots. Structs with scripts cannot sit in arrays inside a member.
- **State & proofs:** One instance runs at a time; wait point, deadline, and locals live across `wait` are saved/hashed/replayed. Live locals require declared types (`A013`, no views/refs). State proofs expire across `wait`. `while` loops waiting on every path need no `bound`; otherwise `bound N` counts per-tick iterations (`R009`). Only scripts may `wait` (`E015`, never inside callees, `else`, population loops, or handed blocks).
- **Edits:** Waits match by text (minus numbers) and occurrence order; changing duration keeps the deadline. Removed waits or changed live locals stop the script (`LAY07` requires `migrate { knock.stop() }` for player plans).

### Ports

Worlds mutate only their own state. `export` exposes an instance's state field or function; `port` binds it to another world's input.

- **Read:** `export level = Tide.level` (requires `export state`) binds `input sea: fixed64?` (or `[fixed64; 4]?` read-only view, counting in reader `cpu` budget; no arrays inside exported structs). Yields `none` until the exporter completes a tick, or while it is [stopped](plan.md#a-tick-that-fails).
- **Ask:** `export cast = Tide.cast` exposes a fn taking `&State` and `asker in 0..160` (assigned per asking slot; plain `u32` for local callers).

```puck
input net: Tide.cast                        // port net from tide.cast
tick {
  if let caught = net.answer { hold = sat(hold + caught) }
  if lowered and net.ask(size = 20) { casts = wrap(casts + 1) }
}
```

  `net.ask(...)` returns `false` while waiting; `net.answer` is `some` only on the arrival tick; `net.waits` is true while pending; `net.question` keeps the last request. Arrays (`input rods: [Tide.cast; 40]`) give each slot its own asker ID.
- **Exported scripts:** `export script carry(who: asker in 0..40, ...) -> bool` answers on `return` (`N009`), running one asker at a time (random draw picks next). Edits removing its wait restart it with the same question while keeping prior state writes.
- **Start a world (`new`):** `input duels: [Duel.play; 8] // port duels from new duel.play` spawns a world per question that ends on answer. Reads its creator via `port`, and asks it or a world that lasts. It takes the questions that it has open with it, so wait for their answers before you return. Shares creator's save and seed. Node caps at 4,096 concurrent worlds (excess wait). Stopped child keeps `waits` true until fixed by edit.
- **One world for each key (`by`):** `world dungeon by party { ... export clear = Dungeon.clear }` is a world for each value of the parameter `party` that a question has named. Each exported function takes this parameter, always with the same type (`W016`). Askers write nothing new: `port raids from dungeon.clear` and `raids[i].ask(party = 7, room = 3)` lead to the dungeon of party 7. The first question with a new key starts its world; that world stays, and two askers with one key meet there. It runs on for 60 seconds of play after the last question, or for as long as the head says: `world dungeon by party for 300 seconds`. Then it [sleeps](input.md#a-world-for-each-key) and its time stands still until the next question, so there can be many more of them than run at once. A shorter time gives memory back sooner, a longer one lets a world finish what it does by itself. Only worlds that it starts read its state fields.
- **Numbers of askers:** `who` is the same for all questions of one place as long as `asker in 0..n` has room for all that ask. Worlds that come and go can be more than that. Then a place can have another number for its next question, and more than `n` at a time wait for their turn. So keep what belongs to a player or a party under a key that the question brings, not under `who`.
- **Guarantees:** Each question is decided once and answered once (≥ 2 ticks at equal rates; do not depend on latency). Decider processes arrived questions before ticking in a random-drawn order. Co-running worlds save atomically. Questions to stopped/absent worlds wait; pending answers still arrive. Use `T?` results to allow refusals. Test locally with `let net = stack(Tide.cast)` (or `stack([Tide.cast; 40])`). See [wire format](input.md#5-ports).
- **Hand over:** `input beyond: [enter; room]` ([meadow](../worlds/meadow/meadow.puck)) passes an object to a peer world, freezes it while `waits`, and drops it only after `answer` confirms acceptance. See [format](input.md#5-ports).
- **Take players along:** In a world with `seat pads from enter`, whoever asks `enter` brings the player at the same place of their own seat, with the device. `enter` answers with `bool` or `T?` (`W017`). If it takes them, they are at `pads[who]` from the next tick on, and `who` stays theirs until they go on to another world in the same way. If every place is taken, the answer is `false` or `none` without a call. While the question waits, their device is at rest but there. The port has as many places as the seat of its own world. The window goes with the first player, and a world with a key [stays awake](input.md#where-a-player-is) for its players.
- **Edits:** `puckc run` plays worlds [together](../bootstrap/Compiler/README.md#playing-worlds) and applies edits atomically across worlds between ticks (decided answers arrive first). Signature changes withdraw undecided questions (`waits = false`). Rename exports with `export fish = Tide.cast from cast` to preserve asker IDs.

## 9. Interfaces

Import interfaces by name; implement after `implements`. See [Os](../src/os/os.puck) and [plan §1](plan.md#1-products-and-their-keys).
Neither side exports types or constants; signatures exclude structs and enums. Functions default to node effect; `pure` impls may use scratch. Floating-point ops require a float type in the signature.

## 10. Exports, enums and flag sets

`export` exposes functions, constants, structs, enums, flag sets, and dependent types (qualified by module). Boundaries allow scalars, vectors, bools, pointers, enums, array-free structs of these, struct refs, and [views](#11-views).

- **Unnumbered enums:** 1–256 variants (`enum At { shelf deck(u8 in 0..4) }`). Qualify `At.shelf` when untyped. Payloads allow numbers, vectors, bools, enums, and array-free structs. Equality compares variant + payload; no ordering. `match` is exhaustive with no `else`; arms list variants or bind one payload (`deck(d)`). Initialize enums in state (`rows: [[At; 4]; 2] = .shelf`). For [migration](layout.md#7-zeroing-and-what-migrations-derive): `slot(u8 in 0..4) from deck` keeps payload, `shelf from deck()` drops it (keep `()` in later edits), `shelf(u8 = 5)` defaults new payloads.
- **Numbered enums:** `enum Exit: u32 { good = 0 refused = 1 }` (8–64 bit int). Converts to/from backing int (`Exit(n)` is direct if proved valid, else `T?`).
- **Flag sets:** `flags Use: u32 { read = 1 write = 2 }` (any integer backing). Converts both ways, supports `| & ^ ~` within the type. `retired execute = 4` reserves removed bits.

## 11. Views

### Access

`[T]` is read-only (recursively); `&[T]` is writable and converts to `[T]`. `[T; N]` and `&[T; N]` require length `N`. `length(v)` returns `u64` elements; `size(v)` returns bytes (max 2³² − 1).

- Slice with `v[..]`, `v[a..b]`, `v[a..=b]`, or `v[a..]` (nonnegative indices). Read-only unless `&v[..]` or writable context. Overlapping views see writes in statement order.
- `stack([T; N])` allocates a zeroed/defaulted writable buffer (max 1 MiB; dynamic lengths allowed when proved ≤ bound). `stack(Cursor)` allocates a struct in place (`&cursor`).
- `stack(value)` makes room for a struct or a list and writes it there: `let wait = stack(Vk.SemaphoreSubmitInfo(semaphore = x))` is `let wait = stack(Vk.SemaphoreSubmitInfo)` and `wait = ...` in one, and `stack([a, b])` is a writable `&[T; 2]`. The type is that of the value, or for a list that of the elements which the place expects: `let counts: &[u64] = stack([1, 2])`. Members without a default are fine, since all are written. Where a view is expected, `[]` is one that shows nothing.
- An argument for `[T]` can be a list, `total(of = [a, 2, b])`: its elements are worked out in order and lie in a buffer of the calling function, as with `stack`, or in the module if all are numbers known while compiling. So can a member of a struct that is made, `Part(key = key, was = ["then", "before"])`. Each element says what an open `T` is. Shader functions take no list, and `&[T]` none but `[]` (`T011`).

Raw `view_from_pointer([T], p, n)` checks byte count (caller guarantees validity/lifetime). `address(v)` recovers `ptr`. Integer views support unaligned little-endian `load` and `store` for ints, int vectors, enums, and flag sets.

### Room from a source

`room([T; n], &source)` returns a zeroed writable view `&[T]?` from a `Memory.Source` ([std](../src/std/README.md)), such as an arena's `source`:

```puck
module Doubles
import Memory

/// Returns `items`, each twice as large, in room from `from`, or `none` if that has no room.
export fn doubled(items: [u32], from: &Memory.Source) -> &[u64]? {
  let all = room([u64; length(items)], &from) else { return none }
  for i in 0..length(items) { all[i] = u64(items[i]) * 2 }
  return all
}
```

- Requires `else` or `if let` (`T032`); also fails if byte count exceeds 2³² − 1. Gives all-zero bytes (not struct defaults), so zero must be valid for `T` (`A003`). A view whose bytes are zero shows nothing.
- `T` may hold views, as in `struct Entry { key: [u8] value: [u8] }`. The room outlives the function, so what such a view shows has to outlive it too: a parameter's view, text, a constant and other room do, a `stack` buffer does not (`E011`). A call that puts a view it is given into new room keeps it there, if its result or what it writes can show that room.
- `room([T; n], &source, old)` resizes an existing view from the same source, preserving common prefix and zeroing new tail (`n = 0` frees it; failure leaves `old` intact).
- Lifetime is unchecked (valid until source resets or closes). Node-only (`E002`); tests use `Arenas.over(of = &arena, room = stack([u8; 1024]))`. Only `raw` modules construct a [`Memory.Source`](../src/std/memory/memory.puck).

### Failure

Unproved accesses, range checks, `view_from_pointer`, or `T?` calls require `else` on bindings/assignments (block must exit via `return`/`break`/`continue`), or `if let`.
Conditions, returns, and RHS of `and`/`or`/`then` require proof. `let _ = e` discards `T?`/`room` without `else` (reads in `e` still need proof).
Standalone calls (`step(at = i) else { missed = true }`) run `else` inline without exiting.
Before `else`, integers use [exact width](#operators-and-loops) (only the final result must fit; vector lanes still need proof except inside `sum`).
In bindings, assignments, returns and arguments (`f(x = v[i] else 0)`), expression `a else b` provides a fallback (parenthesize elsewhere, e.g. `(map[y][x] else 0) + 1`), evaluated lazily.
`T?` holds scalars, vectors, views, enums, or array-free structs (default `none`, testable with `== none`; calls returning `T?` compare directly to values, e.g. `previous_prime(n = 3) == 2`).

### Proofs and lifetimes

Beyond [ranges](#how-the-checker-infers-ranges), the checker tracks `a + k <= b` between integer names and named view lengths (preserved by value-preserving casts; bind products/calls/lanes first).

- `let x = y + k` gives equality; `taken <= 4 - bag` gives `bag + taken <= 4`; bounds on `min`/`max`/`clamp` split and propagate; `a + b` is ≥ `a + low(b)` (`v[a..a + b]` has length `b` for `b >= 0`).
- Linear relations chain transitively and survive writes to intermediate names. Loop invariants hold if preserved across one iteration (including `break`/`continue` paths).
- For `low <= high`, `low + (high - low) / 2` and nonnegative `(low + high) / 2` stay in `[low, high]` (and `< high` if `low < high`).
- For `a, b >= 0`: `a / b`, `a % b`, `a >> n`, `a & b`, `a - b` are ≤ `a`; `a % b < b`; `(a & b) <= b`; `a / 2 < a` for `a > 0`; `(a * b) >> n <= b` when `a < 2ⁿ`.
- Constant integer division obeys `k * (x / k) <= x` (`for k in 0..n / 64` proves `k * 64 + 64 <= n`; `>> 2` counts as `/ 4`).
- `let s = v[0..n]` gives `length(s) <= n` (slices keep length bounds for constant starts or same-base offsets like `v[n - 8..n]`). `wrap`/`sat` drop relations. `for` counters keep initial bounds inside the loop only.

Refs and fixed-length views bind only as params or inferred `let`s. Views may nest in structs inside views, never in state, inputs, constants, cells, or foreign calls.
Local buffers cannot escape through returns, stores, or calls that keep them (`E011`). What a function keeps is found from its body and from what it calls, also in cycles: for each view that it is given, and for those that this one shows, whether it may stay in its result, in what another parameter shows, or in room. So `w.said(form = "$ of $", with = [a, b])` is right with a list made on the spot if `said` only reads `with`, or keeps the texts and not the list. The interface of a module says it of each export, so callers are checked again when it changes. A `foreign` function, one of an `interface`, and a raw function that takes an address count as keeping all, and so does a block with what the function that runs it gives it. A view shows elements of its own type, so no `[u8]` can show a `[u32]` after any call; it may be part of another view, or an array inside what one shows. A raw function that makes elements of another type through `address` answers for how long they hold.
`if let b = &brick[i]` / `match &key[k].at` bind struct payloads in place; any possible write to the enclosing enum/optional type, passing writable storage containing it, or calling/forwarding a handed block expires the ref (`E014`).

## Form

`puckc format` is idempotent: 2-space indents, 120-column soft wrap (except indivisible literals and line comments), preserves open blocks, member groups, multi-line lists, single blank lines, and 4-space doc indentation.

## Documentation

Use [`///`](words.md#comments) on modules, exports, interface functions, and exported members/variants/state fields.

- In a comment, `//` or `///`, `[name]`, `[Module.name]` and `[Module.Struct.member]` are links: names joined by dots and nothing else, outside backticks and without a `(` behind them. A link names what code in its place could name (parameters and members too) and needs no import. One that leads nowhere is refused (`D002`); `puckc rename`, `change` and `move` change links with the code, and `puckc ask` lists them.
- Backticks hold plain code text, which nothing resolves. In `///` a name with `_` is a link or stands in backticks (`D003`; capitals exempt).
- Follow functions, constants, `script`, `begin`, or `tick` with any number of `property` and `example` blocks in any order; place `workload` blocks last. Each runs alone (`property(...)` in an `example` calls the nearest preceding `property`).
- Test bodies allow `if`, `match`, `while`, `var`, and early `return`. Standalone condition lines assert and fail immediately if false; `return x == 0` checks and ends; reaching the end passes.

```puck
property(x: u32) {
  if x == 0 { return true }
  let h = half(x = x) else { return x % 2 == 1 }
  h < x
  h * 2 == x
}
```

- `stack(State)` / `stack(Keys.State)` start states with defaults (running `begin` unless owner inputs exist or called explicitly). Tests may call concrete modules (including node code), excluding host, libraries, cells, `unbounded` loops, and optional CPU instructions (`X002`).
- `property` accepts scalars, vectors, bools, enums, structs, optionals, read-only views, and [populations](#populations). It draws 400 repeatable cases (edges first), then runs exhaustively if ≤ 400 inputs or estimated ≤ [2³⁰ interpreter steps](../bootstrap/Compiler/Products/Trials.cs). Views get up to 3 elements, named sizes ±1 (up to 39), or prior view length.
- Both run as machine code in a separate process (re-running failures in the interpreter to explain), across both ISA 1 and ISA 2 when generated, with a 10 s CPU timeout. `check` caches and runs them; `build`/`compose`/`link` check without running.
- `puckc plant` injects single simple mistakes and reports unspotted ones plus unreached functions (`--all` adds indistinguishable/excluded mutations). `serve`/`run` run affected tests after publish (`--ticks` runs at end and exits 1 on failure). Doc/test-only errors leave products unchanged.

### What a function usually gets

`workload [name](parameters) { ...; call }` declares representative inputs for [estimated time](budget.md#2-the-plans-budget-section). Parameters (scalars, vectors, bools) draw uniformly within their declared ranges.

```puck
workload(x: u64 in 0..1048576) { align_down(x = x, to = 64) }
workload(axis: fixed64x3 in -1..=1, turns: unit64 in -1..=1) {
  let q = about(axis = axis, turns = turns) else { return }
  inverse(q = q)
}
```

- Only the final call is timed (result kept, including `none`). Literals in the call constant-fold; drawn params never do.
- `return` or false condition redraws; rejecting > 50% is refused. Keywords `bench`, `benchmark`, `usual`, `typical`, or `profile` suggest `workload`. Multiple blocks on one function require distinct names.
- `usual/records` checks each block against [recorded calls](budget.md#2-the-plans-budget-section), unless a comment contains `Gallery model, not recorded` citing gallery source code.

## Diagnostics

- `puckc check --fix` applies only [edits marked `fix`](words.md#messages); `--json` outputs JSON Lines (one per remaining diagnostic after `--fix`).
- `also` groups uses of a missing name. Dependent diagnostics are suppressed until earlier errors are fixed.
- `puckc explain [code[.case]]` reads built-in examples from [`explain/says.txt`](../explain/says.txt) (verified by `front/explained`).
- Files with `// says` comments are [cases](../cases/README.md) tested by `puckc check --each cases` (and left untouched by `--fix`).
