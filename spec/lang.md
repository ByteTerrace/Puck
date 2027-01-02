# Language reference

[Make a world](author.md) · [Numeric results](arithmetic.md) · [Effects](pir.md#4-effects-and-the-verifier)

[1. Source & passes](#1-source-and-drawing) · [2. Migration](#2-migration) · [3. Seats](#3-seats) ·
[4. Values & control](#4-values-and-control) ([types](#types-and-literals), [ranges](#ranges), [facts](#facts),
[recursion](#functions-that-call-themselves), [generics](#functions-for-several-types), [behaviours](#behaviour-handed-to-a-function),
[tables of functions](#functions-in-constants), [open types](#a-type-left-open), [queries](#queries), [operators & loops](#operators-and-loops), [built-ins](#built-ins), [random](#random-draws)) ·
[5. Node & host](#5-node-and-host-code) · [6. Arrays & populations](#6-arrays-and-references) · [7. Nodes](#7-nodes) ·
[8. Worlds](#8-worlds) ([scripts](#scripts), [ports](#ports)) · [9. Interfaces](#9-interfaces) ·
[10. Exports & enums](#10-exports-enums-and-flag-sets) · [11. Views](#11-views) ([alloc](#memory-from-a-source), [failure](#failure), [proofs](#proofs-and-lifetimes)) ·
[Form](#form) · [Documentation](#documentation) · [Diagnostics](#diagnostics)

## 1. Source and drawing

Names match `[A-Za-z_][A-Za-z_0-9]*` and distinguish case. Built-ins need no import.
`Lists.push` names `push` of the module or interface `Lists` among the sources given and the standard modules, with
`import Lists` or without. A declaration, a parameter or a variable called `Lists` wins where it can be seen, and is
refused beside such an `import` (`N002`). To need a module is the same either way, so imports and uses together form
no cycle (`N013`).
Whitespace separates tokens. A newline before `(` or `[` starts a new value. Any other line goes on with an
expression that it can, such as `- x` below `let y = a`. There a line may not begin with `-` or `&` right in front of
its operand, nor with `.` and a name: write `- x` to go on, or `(-x)` for a value of its own.
`//` ends at newline. Hex integers need `0x` and at least one hex digit, binary ones `0b` and at least one of `0` and `1`. The `x` and the
`b` are lowercase. A `_` may stand among or behind the digits of a number, as in `1_000_000` and `0b1010_0000`.
Source is UTF-8. Escape direction marks.

- A string gives a byte view `[u8]`, or a zero-terminated address where `unsafe` code expects `ptr`.
- Single-line escapes: `\n`, `\r`, `\t`, `\0`, `\"`, `\\`, and Unicode scalars such as `\u{1F41F}`.
- In double quotes `\x` takes exactly two hexadecimal digits of either case and writes one byte.
  `"\xC2\x81"` and `"\u{81}"` give the same UTF-8. A byte above `0x7F` can also leave the view
  ill-formed. `"\x81ok"` holds three bytes, which a `for` visits as in any other `[u8]`.
  `Utf8.valid(bytes = "\x81ok")` is false. A walk with `Utf8.decode` gets `valid = false` and
  length 1 at the first byte. Single quotes do not take `\x` (`L004`).
- A line ending in `"""` opens literal text. The closing `"""` starts a line after zero or more spaces; strip that many spaces from intervening lines and join with LF. Empty lines may stand bare.
- A single-quoted character is a bare integer (`'0'` is 48). Allow one printable ASCII character or `\n`, `\r`, `\t`, `\0`, `\'`, `\\`, `\u{0}`–`\u{7F}`. Multi-byte UTF-8 characters are refused. Convert to specify a width: `u8('0')`.

### Passes

A compute pass produces one value per element for the rest of this frame.

```puck
pass scaled: compute(777) {
  kernel(i: element_index) -> u32 { u32(i) * 2 }
}
```

The count is constant in `1..=4,194,240`. Index `i` is an `i32` in `0..count`.
Later stages of this instance can read `scaled[n]` with a proved index.
Each result is a 32- or 64-bit number or vector outside simulation state.

In `where T in any`, a vector result fills one `T`. Passed blocks can read
`shown` and earlier results. A void call can end a loop or branch.
The stage must still produce its output.

A graphics pass draws triangles on the screen.

```puck
pass lamps: graphics(screen, clear = (0, 0, 0, 1)) {
  vertex(i: vertex_index, n: instance_index) -> (position, ink: float32x3) {
    ((corner(i), 0, 1), (float32(n), 0.5, 0))
  }
  fragment(ink: float32x3) -> color0 { (ink, 1) }
  draw 3, instances = 2
}
```

The options behind `screen` are `depth`, `blend = over` or `blend = add`, and `clear`, a constant color.
Only the first graphics pass in a module may set `clear`. Draw opaque passes
first, then blended passes back to front. See [blending](frame.md#4-the-frame-program)
for premultiplied `over` and additive `add`.

A vertex stage takes `i: vertex_index` and optionally `n: instance_index`.
Both are an `i32`, so a `draw` counts up to 2,147,483,647 vertices and as many instances (`R008`).
It returns `position` or a tuple such as `(position, ink: float32x3, cell: u32)`.
Fragment inputs match extra outputs by name, order and type. Floats interpolate
in perspective. Integers come from the first vertex. A fragment returns
`color0`, exits with `discard` or, with depth, returns `(color0, position)`
to push depth farther away. Both stages see `screen_size: float32x2` in pixels.

`shown` reads snapshots of local state or an [owner's exported state](#8-worlds), accepting members and proved indices.
`.count` of a population there, as in `shown(flock.count)`, counts the members that the snapshot has. It is a whole
number, so `shown` gives that of the later tick. Today each read goes over the whole capacity: a loop in each element
or pixel that asks, of one word of the snapshot for each 32 slots.
For `let w = shown(walls[n])`, each member is read where used: fixed-point lanes become `float32`, booleans stay `bool`, and integers/flag sets through 32 bits become `i32` or `u32` by signedness.
Constants and table elements follow the same rules without `shown` for shader types. Shader tables hold at most 256 elements.
`shown(pos - eye)` subtracts matching `fixed64` scalars or vectors before conversion.
Compare occupant IDs with `shown_before` and `shown_now` to avoid interpolating across slot reuse.

`latest(field)` reads the current snapshot without interpolation. Repeated
reads agree during a shader run, so struct facts hold. With `shaderInt64`,
`fixed64`, `unit64`, `i64` and `u64` keep their stored types. Thus
`float32(latest(radius) * latest(zoom))` rounds and saturates before conversion.
Sampled structs support comparison and calls when every member keeps its type.
For mixed `u32x3` and `fixed64`, pass `latest(lights[i])` and interpolate
individual members with `shown`. Enums with payloads and optional values are read
from one tick, the latest unless `shown_before` asks for the earlier one. Open them with
`match`, `if let` or `else`. Their payloads convert as other members do.

## 2. Migration

`puckc check` accepts a draft. Composition in the same output directory
resolves `old` against the prior plan and layout.
Rename a field with `level: fixed64 = 0 from height`, or drop it with
`retired total`. See [field lineage](layout.md#5-field-identity-and-lineage).
A script goes on under another name with `script stun() from daze { ... }`: it has a [field of its
own](../cases/scripts-that-had-another-name.puck) in the state or the struct.

For a change of units, introduce a new field. The [composer](../src/compiler/derivation.puck)
copies an unchanged instance layout without calling `migrate`, even if
another instance changed.

```puck
state {
  millilitres: u64 = 0
  retired litres
}
migrate { millilitres = u64(old.litres) * 1000 }
```

Read prior state through `old` (using old variant names); a field that this state does not have is refused (`N010`). Assign each non-array field at most once; write array elements in place.
A `migrate` runs between two ticks, so it can call `&State` functions and start scripts, but [has no inputs](../cases/refused/near-migrations.puck) (`N009`) except number arguments.
`check` also reads it where [no older state is known](../cases/migrations-without-a-state-before.puck); what comes from `old` is then taken as right. A `migrate` that reads `old` there is not judged for memory, and `check` says so.
Unassigned fields keep [derived values or defaults](layout.md#7-zeroing-and-what-migrations-derive), even on early return.
Removing [`migrate`](plan.md#7-migration-programs) too soon lets older saves take those values silently.

## 3. Seats

Inputs bound to `seat gamepad` share a command type. Use a state
struct that accepts all zeros at rest, or an array of optional records
for several players. See [device mappings](input.md#7-devices-and-players)
and [player transfers](#ports).

## 4. Values and control

### Types and literals

Types are `bool`, [integers](arithmetic.md#3-integers), [fixed-point numbers](arithmetic.md#2-fixed-point), structs, enums, and flag sets.
Floating-point code adds `float32`. Append `x2`, `x3`, or `x4` for vectors. Parentheses group or form vectors; brackets form arrays (including `[x]`).
A program stays within these limits (`R013`), and the message names the one that it passed:

- A type is at most [64 types deep](../cases/refused/R013-deep-types.puck). Arrays, views, structs and enums stand in
  each other, and the number at the bottom counts as one, so `[[u8; 2]; 3]` is 3 deep. All that walks through a type
  counts on this. So is a [number that a type takes](../cases/refused/R013-formula.puck) at most 64 operations deep,
  where its operands are numbers that are left open; a chain that adds constants to one stays one operation.
- [Statements and expressions](../cases/refused/R013-nesting.puck) stand at most 100 one inside another. A block, a
  statement and an operand inside another each count one, while `a + b + c` and `else if` add none. Each walk over a
  program goes a call deeper for each, and has its stack for so many.
- At most 1,000 `else if`, arms of a `match` and lines that may leave their block stand one behind another, since the
  compiled code puts what follows each of them one level deeper. A line may leave if it has a `return`, a `break` or a
  `continue` in it, and every line of a test may. A `match` of up to 129 arms is asked arm after arm, so what stands in
  one of its arms has the arms in front of that one behind it, as an `else if` has those in front of it. A longer `match`
  finds its arm by halves, and there the arm counts for as many as the count of the arms, less one, has bits. Those that
  count at a place are the `else if` and arms that it stands behind, and the lines in front of it in its block and in the
  blocks around it, and itself, that have lines behind them. [One line too
  many](../cases/refused/R013-lines-that-leave.puck), [one `else if` too many](../cases/refused/R013-else-if.puck) and
  [arms in arms](../cases/refused/R013-arms-in-arms.puck) are mended by moving a run of them into a function, or a run of
  `else if` or lines by writing it as a `match` or a table.
- Where a module passes the second or the third of these limits, nothing else in it is checked until that is mended.

- Suffix (`0.1fixed64`) preserves exact literal value; conversion (`fixed64(0.1)`) rounds. Otherwise the other operand or destination supplies the type across `+ - *`, `min`, `max`, `clamp`, `if` branches, and vector lanes.
- The minus sign belongs to the least signed literal. This also holds inside `wrap` and `sat`. For example, `-128i8` fits and `128i8` does not.
- Untyped integers default to `i32`. Decimals and vectors require a type, also as [each way of a choice](../cases/refused/T039-arm.puck), except decimals in shaders default to `float32`.
- What operators make of numbers without a type is exact, and is rounded once by the place that takes it: `10 * 0.21`
  goes to a `float32` [as the one nearest to 2.1](../cases/sums-without-a-type-as-floats.puck).
- Bare integer expressions evaluate before checking that the result fits. Width-dependent `~`, `wrap`, and `sat` need a typed operand (`wrap(5u8 - 6)`).
- In a [fixed-point formula](arithmetic.md#fixed-formulas), a decimal beside an integer defaults to `fixed64`. A place that expects a `fixed64` says so to every product in it, and there a literal or integer paired with `unit64` takes `fixed64`. It reaches the product through signs, `+ - * /`, `abs`, `sqrt`, `min`, `max`, `clamp` and the ways of `if` and `match`, also where [a lane is taken](../cases/lanes-of-formulas.puck) of a vector of them or the `sum` of its lanes. Such a place is a result, an argument, a store, what `fixed64(...)` converts, and also what stands beside a `fixed64` in either order: the other side of a sum, a product, a quotient or a comparison, another value of `min`, or another way of a choice. So `a * sqrt(w * 9)` and `sqrt(w * 9) * a` are [one value](../cases/expected-products.puck), and so are `sqrt(w * 9)` and `fixed64(sqrt(w * 9))` as a result. `round`, `floor` and a `let` without a type expect none. Nothing else changes its type for what is expected: in `fixed64(if c then w * 0.5 else -u)` the first way is a `fixed64` and the second [still a `unit64`](../cases/refused/T001-expected-product.puck), so write `fixed64(-u)`.
- Each factor of a product has its own type, also a vector that is written there: its lanes say the type, [as a name of the same vector does](../cases/written-factors.puck). So a `unit64` vector stands beside a `fixed64` one in either order, and lanes without a type take that of the other factor. So is [what a sign, an operator, a choice or `abs`, `min`, `max`, `clamp`, `sqrt`, `wrap` or `sat` makes of one](../cases/written-factors-made-of.puck). The other side of a sum and what a vector is divided by [have the type of the first](../cases/refused/T001-written-factors.puck).
- Integers convert implicitly to fixed-point if their inferred range fits, and to `float32` within ±2²⁴ (wider integers need `float32(...)`). Integer quotients require explicit conversion; bare integer division in fixed/float context must be exact (`8 / 2` is 4; write `7.0 / 2` for 3.5).

`secret` before the type of a whole number of up to 128 bits or of a truth value says that
[nothing may tell of it](secrets.md#1-in-a-source): `secret u8`, `[secret u8; 32]`, `[secret u8]`.
Code that holds a secret takes the same time and touches the same memory whatever it is, which `puckc` checks of the
source (`SEC01` to `SEC09`), of its steps and of the machine code. What is worked out of a secret is a secret.
A public value goes where a secret is due, and only `reveal(x)` goes the other way. `secret_as(B, u32)` is a `u32`
that is a secret if `B` is, for a [function for several types](#functions-for-several-types) such as
`fn update(h: &Hasher(B), bytes: [B]) where B in u8, secret u8`.

An untyped `const` stores its parenthesized expression and types at each use (`const third = 1.0 / 3` stays exact).
A constant number has a type only if one is written, and any other value keeps its own. After `const n = tzcnt(u64(4096))`, `n` is the number 12 and fits wherever 12 does.
It may contain whatever a typed constant may, except a block. `wrap(n)`, `sat(n)` and `~n` need a type, so write one there (`const n: u32 = ...`).
Integers made only of constants and plain numbers with `+ - * / % << >> & | ^`, `min`, `max`, `abs`, and `clamp` are exact, also where constants have types:
with `const edge: u32 = 65536`, both `-edge` and `edge * edge` are allowed, and the place that takes the result has to hold it.
A result that fits the type of its constants keeps that type. Inside `wrap` and `sat` the type counts as it does for variables.

### Ranges

A declared range sets constant limits on an integer or fixed-point state field, member, array element, parameter, result, or local (`speed: fixed64x3 in -300..=300` applies per lane).
In types, loops, and slices, `a..b` excludes `b` and `a..=b` includes it. Declared ranges must be nonempty. Omitted ends use lane limits.
An integer result's upper bound may be a parameter of the same type (`-> T in 0..b`), or for `u64` a view's length (`u64 in 0..length(items)?`).

- The checker proves that writes, arguments and returns lie within a declared range after [rounding](arithmetic.md#1-notation) (`R015`), and that an integer lies within its type (`R001`), unless code handles [failure](#failure).
- A `fixed64` without a declared range stops at the ends of its type in every place, and nothing is said. So does a `unit64` where its type is written: at a typed name, a write such as `+=`, an argument, a member and a return.
- A `let` or `var` without a type [is refused](../cases/refused/R001-unit64-names.puck) (`R001`) where it takes a formula of `unit64` that may pass an end of the type, a vector and [a lane of one](../cases/refused/R001-unit64-lanes.puck) as a number: `a * (w * 3)` goes on with the whole, and a name would not. `let s: unit64 = w * 3` and `let s = sat(w * 3)` mean the end, `clamp` a nearer one, and `let s = fixed64(w) * 3` [the whole number](../cases/unit64-names.puck). The same holds for what a `min`, a `max` or a `first` over a loop takes.
- Read-only views accept narrower element ranges; writable views and references require identical ranges. Atomics, `load`, and `store` use unrestricted words. `unsafe` and foreign code must preserve declared ranges.
- See [fixed point](arithmetic.md#2-fixed-point) for roots and divisors and
  [integers](arithmetic.md#3-integers) for shifts and overflow.

#### How the checker infers ranges

Given `state { lit: u32 in 0..=24 }`, `lit - 1` spans −1 through 23.
A guard proves the write fits.

```puck
tick { if lit >= 1 { lit = lit - 1 } }
```

Loops track locals and a tick's own fields. Through `own: &State` they lose
track of `own.lit`, so this function counts locally and writes once.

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
| `a / b` (`b` spans but excludes 0) | integer magnitude ≤ `abs(a)`. A nonnegative dividend alone does not exclude a negative quotient. Fixed point takes the type range. |
| `a % b` | zero or sign of `a`, magnitude ≤ `abs(a)` and below the largest divisor magnitude |
| `a & b` | zero through the upper bound of a nonnegative operand (the smaller bound if both) |
| `a \| b` (both ≥ 0) | at least the larger lower bound and at most the smallest all-ones mask covering both |
| `a ^ b` (both ≥ 0) | zero through that mask |
| `min`, `max`, `clamp(x, a, b)` | endpoint-wise; `clamp` as `min(max(x, a), b)` |
| `abs(a)` | distance from zero |
| `if c then a else b` | union of branch ranges under each condition |
| conversion, `floor`, `round`, `raw` | converted endpoints |
| `wrap`, `sat` | unchanged if in range; else type range (`wrap`) or clamped ends (`sat`) |
| `x * x` | nonnegative for identical stable expressions, including casts of tracked reads, and fixed-point polynomials |
| `a + (b - a) * t` (fixed, `a` name, `t` in `0..=1`) | union of ranges of `a` and `b` |

Other expressions take their type's range.

**Conditions.** A branch or `while` body inherits its condition. After an
early exit the surviving path keeps the opposite facts. Merges keep shared
facts. Comparisons narrow names and
can exclude zero. `x != c` takes the number `c` from the range of `x` where it is
one of its ends, and where `a <= b` is known `a != b` proves `a < b`.
Boolean operators propagate constraints. A true `all`
or false `any` bounds every lane. What is below `min(a, b, c)` is [below each of
them](../cases/least-of-several.puck), and what is above a `max` is above each.

Where a condition cannot hold by what is known of its numbers, nothing gets
behind it. No range, index, count or divisor [has to be proved
there](../cases/where-nothing-gets.puck), and what a way that nothing takes
would give does not count behind it. Types are checked as anywhere, but for [a count of lanes](#functions-for-several-types). Such a condition
is no mistake, since a type or a constant can decide it. The variant of an enum
is no number: each arm of a `match` over one is checked.

Behind `b < a` the difference `a - b` is at least 1, and behind `b <= a` at least 0, with or without a sign, where
the parts cannot be further apart than the type reaches: `i32` in `0..320` cannot, two of any `i32` can. Comparing a difference
or its absolute value bounds both directions per lane. Linear combinations
retain constant offsets, so `y * 16 + x + 1 < 256` bounds that index.
For nonnegative `n`, comparing `n % k` with constant divisor `k` can narrow
`n`. Facts about an immutable binding propagate to its immutable inputs and to a copied location until a write.

**Writes.** A write invalidates facts about its target. A repeated read of
`v[y * 16 + x]` denotes the same value until a conflicting store, writable
call or index change. Disjoint indices and distinct members keep their facts.
A read from a shared place can give a different value each time. An unknown alias of a shared place also counts as shared.

**Loops.** In `for i in a..b`, the counter spans `low(a)..high(b)`.
Entry clears facts about assigned names except accumulators such as
`n = n + e`, `n = e + n`, `n = n - e` or `sum.n += e` where `e` excludes
the accumulator. With at most N iterations changing by s, the shift is
at most (N − 1)s at body entry and Ns at exit. Nested counts multiply.
Fixed-point accumulators saturate at each step, so a bound must also
cover a partial sum starting at the last saturation. An integer gaining at most
one per step keeps its bound relative to the counter, including for a final slice.
A number that turns set otherwise lies [where it began or where a turn puts
it](../cases/limits-set-in-loops.puck), which counts what is known in every turn.
Behind `var at: u32 = 0`, `at = (at + 1) % 8` keeps it below 8.
A count of which each step [only takes away](../cases/counts-that-only-fall.puck) stays at most at what it was, also by
`sat(j -= 1)`, and by `wrap(j -= 1)` where that is proved not to come round. One that only rises stays at least there.

**Polynomials.** For repeated fixed-point names the checker intersects
intervals with Bernstein bounds. The limits are 16 names, degree 15 per
name and 1,024 coefficients (multiply each name's degree plus one). Sums, differences, negations,
products and constant divisions expand. Other subexpressions become
variables, shared for identical pure parts without branches or calls.
A vector counts as one variable. A binding rounds and starts fresh.
Up to four `min` or `max` operations with constants fold if one side always wins.
These rules suffice for acceptance. A checker can prove more.

### Bindings and calls

Module declarations are visible throughout the module. Names are distinct, except a local/parameter may share a function's name (call before `(`, value elsewhere). Only `fn(...)` parameters and [functions in constants](#functions-in-constants) are called as values.
Functions cannot read state fields or inputs by name and may reuse those names; ticks, migrations, and passes reserve them.

- `let` binds once; `var` reassigns. Every path assigns before reading. `let (s, c) = pair` evaluates once and unpacks lanes/members (`_` skips). `let _ = f()` discards any result, including `T?`.
- A result is used. A call alone on its line is refused (`T022`) if its function gives something, unless that says that
  it is `extra`: information that a caller asks for or leaves.

  ```puck
  /// Adds [number]. Returns whether it is new.
  export fn add(of: &[bool], number: u64) -> bool extra where number < length(of) {
    let is_new = not of[number]
    of[number] = true
    return is_new
  }
  ```

  So `add(of = &seen, number = 7)` stands alone, and `if add(of = &seen, number = 7) { ... }` asks. The word stands right
  behind the result. A `T?` cannot have it, since a `none` that nobody asks for would hide what failed, and what a
  `where` asks stays asked: `add(of = &seen, number = n) else { return }`. In a test a truth value alone on its line has
  to hold, also that of such a call.
- An untyped integer `let` without `else` can defer overflow for `+ - *` or negation
  on one type. It computes once, but each use chooses exact width or wrapping.
  With unsigned `n`, `let d = n - 9` can still satisfy `d < 0`.
  A typed binding or `else` forces evaluation at the binding.
- Compound assignments evaluate the destination once, read it, then evaluate
  the right side. `+=`, `-=`, `*=`, `/=`, `wrap(x += e)` and `sat(x += e)` are statements.
- Name arguments and struct members in declaration order (`T033`).
  Evaluation follows written order. The checker
  permits some calls out of order when reordering could change the result,
  as in `Part(was = r.names(), key = r.string())`. If the checker refuses the
  call, bind the arguments that must run first.
- Type arguments come first and take no name. `positional fn` and variadic
  foreign functions take unnamed arguments, including blocks. Built-ins are
  positional except `atomic_compare_exchange`, `add_carry`, `sub_borrow`, `cpuid`
  and SHA steps.
- A `positional struct` takes unnamed members in order (trailing defaults optional). In typed contexts, two or more values in parentheses form one (one unnamed value `Spelling(p)` reads at address `p`, so a `positional struct` needs ≥2 members or a non-`ptr` first member, `T010`).

  ```puck
  positional struct Spelling { text: [u8] op: Op form: Form gives: Gives = .both }
  const spellings: [Spelling] = [
    ("add", .add, .two),
    ("shl", .shl, .shift, .carry),
    Spelling("not", .not, .one, .nothing)
  ]
  ```
- `x.f(...)` looks up `f` only in the module declaring the struct or enum
  of `x`, which nothing has to import or name. Private functions stay local (`N010`).
  `orders.push(order)` means `Queues.push(to = &orders, item = order)`.
  A first parameter of type `&T` requires writable storage (`N011`, `T026`).
  In a tick, `state.f(...)` passes `&state`.
- One remaining argument can omit its name, including a block.
  If a member shadows the function, use `Module.f(...)` (`N008`).
  Modules, `host`, populations, scripts and inputs have their own dot syntax.

  ```puck
  module Orders
  export struct Order { price: u32 count: u32 }
  export fn total(of: Order) -> u64 { return u64(of.price) * of.count }
  export fn add(to: &Order, count: u32) { to.count = sat(to.count + count) }

  module Shop
  fn doubled(order: &Orders.Order) -> u64 {
    order.add(order.count)
    return order.total()
  }
  ```
- A result can identify a branch. After `let next = if at < n then s[at] else 0`,
  `next != 0` proves `at < n` until a name in that condition can change.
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

Callers prove parameter facts (`R020`) or take `else` outside shaders.
A fact counts at most four different names, a length among them.
The callee assumes those facts and proves `result` facts at each `return`.
Callers know the latter on return, for `T?` only when present.
`-> u32 in 0..n` means `result < n`.

Compare linear combinations of integers or fixed-point values up to 64 bits
and view lengths with `< <= == >= >`. A number beside a fixed-point one counts wholes and
not steps: `a + 1 <= b` holds for 1 and 2, and not for 1 and 1.5. Join facts with `and`. Use
`all(least <= greatest)` for vectors. The checker rejects unsatisfiable
clauses (`T047`). Facts belong to the signature, after any type constraints
in a separate `where`. External, foreign and question entries exclude them.

What a clause says of two parameters, as `length(a) == length(b)`, `taken <= bag` or `i + 1 <= n`, the machine code
rests on too ([PIR](pir.md#functions-that-rest-on-what-they-say-of-their-parameters)): a loop over `a` that reads `b` works in
lanes without `if length(a) != length(b) { return false }` in front. So it does on what one says of a parameter and a
number, as `length(a) >= 200`. A sum of two parameters, a multiple or a struct's own `where` helps the checker alone.
Whoever calls an `export` of an image from outside of Puck is trusted: nothing asks the `where` there.

A struct's `where` follows `}`. It speaks of the struct's own members, their lanes and
lengths, and never of a member of a member (`T047`): whoever is lent that member alone can
write it and knows nothing of the fact. Defaults (including zero in `stack`),
constructors and member writes must preserve it (`R021`). For `where low <= high`,
update coupled members together with `s = Span(low = a, high = b)`.
Seats, ports, questions and answers check facts on arrival. Tightening
a state struct's facts requires `migrate` in player plans (`LAY08`).
Local play resets failing members to defaults.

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

Defaults must satisfy state facts. Assume them on entry to `begin`, `tick`
and `&State` functions and after `&State` calls. Prove them before passing
`&State`, at each exit and on leaving `migrate` (`R021`).

Exact integer updates shift known sums. `sat`, `wrap`, fixed-point writes
and loops writing a referenced field drop the fact. Both branches must
preserve it. Scripts update these fields through `&State` functions.
A state that other threads can write cannot declare a fact (`T047`).

### Functions that call themselves

Functions that call themselves, directly or through others, say in their headers how the calls end:

```puck
// Every call of itself is the last thing that it does, so it takes the stack of one call at any length.
fn fib_from(n: u32 in 0..=90, a: u64, b: u64) -> u64 bound n + 1 {
  if n == 0 { return a }
  return fib_from(n = n - 1, a = b, b = wrap(a + b))
}

// The left side keeps its caller and the right side takes its place, so `depth` counts only the lefts.
fn total(of: [Node], at: u32, sum: u64) -> u64 depth 64 bound 4096 {
  if at == 0 { return sum }
  let n = of[at] else { return sum }
  let left = total(of = of, at = n.left, sum = 0)
  return total(of = of, at = n.right, sum = wrap(sum + n.value + left))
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

#### Tail calls

A call is a **tail call** where the function does nothing behind it but give back what it gave. It can be the value of a
`return`, the last thing that a function without a result does, or either of these through an arm of `if` or `match`,
the right side of `and` or `or`, or an `else` in front of the call. A name in between changes nothing: `let r = f()`
with `return r` behind it is a tail call, and parentheses change nothing either. What decides is what the source writes:
an operator other than `and` and `or`, a conversion or a built-in around the result keeps the caller, also one that
leaves the number as it is, as in `f() + 0`, `f() * 1`, `wrap(f())` and `u32(f())` of a `u32`. Four things keep the
caller, so that a call is none:

- Something is done with the result: it is computed with, stored, wrapped in `wrap` or `sat`, made into a `T?`, or the
  callee's result type is not the caller's. A range within the caller's is no difference.
- An `else` or a `match` takes what the callee gives back, as the `else` of a `T?`. An `else` for what is asked in front
  of the call, its limits and its `where`, keeps nothing.
- The call is given memory of the caller's frame: a view or a reference that leads into a `stack` buffer or a variable
  of this call, or that was read from there.
- The call stands in a block that another call runs.

A call by an address and a foreign call are never tail calls.

On a cycle of calls a tail call takes the place of its caller. It leaves no call open and takes no stack, on every
target and however the program runs: any number of them uses the stack of one. A call that is no tail call is open until
it returns. Off a cycle the stack is bounded in any case, and nothing is promised.

#### Limits

- `depth N` (1..=65,536) caps the calls that are open at once, the first included, of the functions that state it. A
  tail call opens none: an open call counts from the time a function with the depth first runs in it until it returns,
  once, whatever tail calls it goes through. So where a function without a `depth` tail-calls one with it, in a call
  that did not count yet, that call counts from there on, and where the depth has no room for it the tail call takes its
  `else` or faults. A constant counts as the program does.
- `bound N` (1..=2³² − 1) caps all calls of one call from outside, tail calls included. A call beyond it takes the
  `else` of that call or faults with the name of the cycle, as one beyond the depth does. That `else` runs in the
  caller, so it leaves a tail call one.
- A formula (a sum of parameters and constants) in the place of either number proves that the sum gets smaller with
  each call of a function on the cycle, tail calls included (`E004`), and counts nothing while the code runs. Its
  constants together fit `i256`, and its values are in the clause's limits (`E017`). `bound` takes a formula only where
  no way through a function makes two calls of the cycle, since it counts all calls.
- `unbounded`, in the place of `bound`, says that the calls need not end. Only node code says it, and only of a cycle
  whose calls are all tail calls.

A circle of calls of which no function states `depth` is a promise that all of its calls are tail calls. One that
keeps its caller is refused (`E021`), which says what keeps it: `bound` alone states no depth. So a cycle whose calls
are all tail calls states `bound` or `unbounded`, and no `depth`, which would say nothing (`E017`).

A cycle that keeps a caller states `depth`. Where its depth is a number and it has a tail call too, it also states a
`bound`, since the depth does not end it (`E017`). Where all its calls are open ones, a `bound` may be left out if the
depth implies at most 2³² − 1 calls (`E017`).

Every circle of calls passes a function that states one of these limits (`E004`). Those that count with a number share
one counter and state the same numbers. Recursive calls may pass refs, views, `&State`, open types and existing block
parameters, but cannot make new blocks. Scripts cannot recurse. A shader takes a cycle whose calls are all tail calls,
with a `bound`; any other recursion in a shader is refused (`E003`, SPIR-V forbids it).

The checker proves a formula for [every version](../cases/recursive-versions.puck), even one that no caller chooses. To
[pass a block on](../cases/recursive-block.puck), write `each(n = n - 1, f = f)`. Each call of `f` sees the writes of
the previous call, including those made deeper in the recursion.

### Functions that stay calls

A compiler puts small functions into their callers. `discrete` in front of `fn`, behind `export` and `positional`, says
that this one stays a function of its own:

```puck
discrete fn twice(x: u64) -> u64 { return wrap(x * 2) }
```

No pass puts its steps in the place of a call of it, and it is never made one with another function. Every call of it
from outside is a call in the machine code and in WebAssembly, with a frame of its own. No pass tells it what its
callers hand it either, so it computes with what it is given, also where all callers give a constant. Inside it the
compiler does as it likes: the [tail calls](#tail-calls) of its cycle are still turns of a loop. A call that is a tail call of its own
cycle is not one from outside. It is for tests and measurements that look at what a call leaves behind or costs, and
for code whose callers must be found in a program. The word says nothing of a shader, since the card's compiler puts
calls where it likes.

A function that takes a block cannot say it, since its code is made for each block that it is handed (`T045`), and
neither can one that takes or gives a `u64x4`, which no call hands over in one vector (`T034`). Only a function of a
module says it: a function of an interface or of a `foreign` block has no steps that could be put anywhere.

### Functions that give memory back

`ends` in the header says which parameters lose their memory. It stands after `depth` and `bound` and before `where`:

```puck
export fn close(of: &Arena) ends of { }
export fn reset(of: &Arena, to: u64) ends of since to { }
export fn reset(of: &Reserve) ends of.source { }
```

- `ends of` ends what was taken from the sources in `of`, and what the views in `of` show, on return. A parameter
  without either, such as a pool's own view, ends itself.
- `ends of.source` names one member. Several clauses may follow each other.
- `since to` keeps what was taken before the call that gave the number `to`, such as `let mark = arena.mark()`.
  A constant ends all of it.

Only the function that gives memory back says so. Its callers, and theirs, learn it as they learn effects. Then
[no view](#proofs-and-lifetimes) of that memory can be used (`E019`).

### Functions for several types

A `where` clause picks a type group checked at the definition. A fact about the parameters stands behind that
with a `where` of its own, as in `where T in any where count <= length(memory)`:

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
| `zeroed` | `any` types that [start as zeros](#failure) ([`alloc`](#memory-from-a-source)) |
| `data` | types that have a [form in JSON](#values-as-json), in Json and JsonSupplies alone |
| `id` | the [ids](#ids) that modules declare |

- `fractional`/`number` drop `float32` if a `T` parameter declares a range. Groups drop `u256`/`i256` when the function uses vectors of `T`.
- Arguments determine `T` and must agree (`T001`). The expected result comes
  next, then literals. Decimals exclude integers. Bare numbers prefer
  `fixed64` to `unit64`. An ordinary call with only bare numbers needs a
  result type. Ticks, `begin`, migrations, scripts, examples, constants and properties exclude
  `float32`. A numeric property covers each remaining type.

`bits(T)` gives a bare integer usable in ranges. `least(T)` and `greatest(T)`
give the bounds of an integer, a fixed-point type or `float32`. No other type has any, and
asking [`bool`, a vector or another type](../cases/refused/T006-bounds.puck) is refused (`T006`), also `float16` and
`snorm16`, which only store numbers. Integer bounds act as literals and supply width for `~`,
`wrap` and `sat`. The bounds of `float32` are [its greatest finite number and the opposite](../cases/float-ends.puck),
as `float32` values. `wrap` and `sat` [refuse them](../cases/refused/T019-float-ends.puck) as they refuse every float.
`unsigned(T)` and `signed(T)` preserve width. `wide(T)` doubles it. `unit(T)` maps fixed point to `unit64` and
preserves `float32`.

**Lanes.** `N in 1..=4` covers scalars (`N = 1`) and vectors (`N = 2..4`): `TxN`, `fixed64xN`, `unit(T)xN`.

```puck
fn mix(a: TxN, b: TxN, t: T) -> TxN where T in fractional, N in 1..=4 {
  let f = clamp(t, 0, 1)
  return a * (1 - f) + b * f
}
```

Arguments and expected result determine `N` (arguments must agree); inside, `N` is a bare integer.
A struct can take just a lane parameter, as in `Box(3)`.
An `if` whose condition only compares `N` with numbers, by comparisons that `and`, `or` and `not` may join, is settled for
each number of lanes, and [only the way that it takes is read](../cases/lane-count-branch.puck) for that number:
`if N == 3 { return v.z }` stands for two lanes too. Where the way that is taken leaves, what stands behind the `if` is
not read for that number either. The same holds for an `if` that gives a value. Each line is checked for at least one
number of lanes that the `where` allows, [also one that no call has](../cases/lane-count-reached.puck), or
[refused as one that none of them reaches](../cases/refused/A006-lanes.puck) (`A006`).
`N` counts lanes where a type is written with it, as `TxN`, or in a function whose `where` allows no more than `1..=4`
and leaves nothing else open. Otherwise it is [a number that a type takes](#a-number-that-a-type-takes).
Shader overloads may have their own lanes (`fn unit(v: float32xN) -> float32xN? where N in 2..=4`).
A caller can specialize an exported generic even when its [body stays in its own image](plan.md#1-products-and-their-keys).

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

Pass a block `(i) { ... }` (`_` skips a parameter), another callback parameter
or a function accepting the full parameter ranges and returning within the
result range. A function for several types [goes by its name](../cases/instances.puck)
too. Prove its required facts (`T046`).

Blocks can run repeatedly or never, in any order. Check limits inside.
If a block writes a captured variable, the call must stand alone (`T036`).
Afterwards the checker uses the variable's declared range.
In `begin`, `tick` or a `script`, a call that passes both `&state` and a block
is also refused (`T036`) if the block uses the state. One that uses none [passes](../cases/state-beside-a-block.puck).
Read structs with arrays in place and pass indices for views.

Each final path supplies a value. Blocks exclude `return`, `break` and
`continue` (`T044`). Callbacks cannot be stored or returned (`T045`).
Calls specialize even in shaders and across modules. A caller can use a specialization by a plain call when the
[body stays in its image](plan.md#1-products-and-their-keys).

#### A block that a call can leave out

With `= none` behind its type a call can leave the block out. The function asks with `if let`, and the name from
there is the block:

```puck
export fn is_before(a: T, b: T, less: fn(a: T, b: T) -> bool = none) -> bool where T in any {
  if let rule = less { return rule(a = a, b = b) } else { return rank(a) < rank(b) }
}

is_before(a = 1u32, b = 2u32)                               // by their own order
is_before(a = one, b = other, less = (a, b) { a.at < b.at })
```

- Each call settles it. The function has a version for either answer, and each has only its part of the `if`: no code
  asks anything while it runs, and what only one part needs of a type binds only the calls that take it. So the
  second call above asks nothing of its `T`, and the first one that it has a [`rank`](#built-ins) (`T011`).
- Outside of `if let` there is no such name (`N001`). To hand the block on, open it and give the call the name from there.
- A function has one such parameter, any other value is given by each call, and types from a list
  (`where T in u32, u64`) do not go with it (`T033`).

### Functions in constants

A constant table can have functions for its elements, and a constant struct can have one for a member.
The number of an element says which one runs:

```puck
struct Monster { pose: u8 in 0..3 = 0 left: u32 = 0 x: i32 = 0 }
struct Pose { ticks: u32 action: fn(m: &Monster) next: u8 in 0..3 }

fn walk(m: &Monster) { wrap(m.x += 1) }
fn fire(m: &Monster) { wrap(m.x -= 3) }
fn rest(m: &Monster) { let _ = m.x }

const actions: [fn(m: &Monster); 3] = [rest, walk, fire]
const poses: [Pose; 3] = [
  Pose(ticks = 9, action = rest, next = 1),
  Pose(ticks = 4, action = walk, next = 2),
  Pose(ticks = 1, action = fire, next = 0)
]

fn turn(m: &Monster) {
  let now = poses[m.pose]
  now.action(m = &m)
  if m.left > 0 { m.left -= 1 return }
  m.pose = now.next
  m.left = now.ticks
}
fn act(m: &Monster, at: u32) { actions[at](m = &m) else { rest(m = &m) } }
```

- An element is the name of a function, which is known while compiling. It is no address and no value. No state,
  variable, parameter, result, payload or open type can hold it, or a struct that has one (`T045`): keep the number.
  So saves, replays and migrations never have a function in them. A parameter does not hold such a struct by `&`
  either, so a function of a struct [cannot take or give that struct](../cases/refused/T045-takes-its-struct.puck), also
  through another one.
- A call names the arguments as the type does. An untyped `let` and a `for` over the table can give an element a name,
  to call it and to read what stands beside the function. Nothing else can be done with one. Where a function takes a
  block, hand it `(n) { steps[at](n = n) }`.
- Each function has to take all that the type can hand it, call its parameters what the type calls them, and give no
  more than the type says (`T046`). It cannot ask for more in a `where`. So a call proves what the type asks for
  whichever function runs, and knows only what the type says of the result. A function for several types is the
  version that the type asks for. Where nothing is to happen, name a function that does nothing: there is no `none`.
- The index is proved or stands before an `else`, as that of any table. [A table by an enum](#built-ins), such as
  `const moves: [fn(x: i32) -> i32; Kind] = [idle = stay, hunt = nearer]`, is called with a variant,
  `moves[kind](x = x)`, and needs neither.
- A call does what all functions there do together: what a simulation or a shader may run, which
  [memory ends](#functions-that-give-memory-back) and which views are kept. Functions that call back through the table
  [state their limits](#functions-that-call-themselves). Where they state formulas of the same
  parameters, a call through the table has the greatest of them. One past a depth that is counted ends the program, also before
  an `else`. A call through a table can be a tail call. Where depths through a table are formulas, the step that chooses
  the function counts as a call too, so they reach at most 32,768.
- The table can be exported, also with functions that only its module can name. It cannot be exported if they take
  `&State`: export a function that calls it. An element of another module's table cannot stand in a table of this one.

A call asks which function it is as a [`match`](#match) asks for its arm, with a call of each function at its end, so the
compiler can put short ones into the caller. Shaders have it too. Where few functions stand at many places a table of
bytes says first which of them it is. Of eight functions or more the place then goes to its call by
[one jump](#many-ways-from-one-number), so 4,096 places for 32 functions take 8 KiB.

### A type left open

`where T in any` accepts any value type without knowing its members, order, or size (`T049`):

```puck
export fn partition_point(items: [T], before: fn(it: T) -> bool) -> u64 where T in any where result <= length(items) {
  var low: u64 = 0
  var high = length(items)
  while low < high bound bits(u64) {
    let middle = low + (high - low) / 2
    if before(it = items[middle]) { low = middle + 1 } else { high = middle }
  }
  return low
}

let low = Views.partition_point(items = keys, before = (it) { it < key })
```

- Allowed ops on `T`: move, store, return, pass, `==`/`!=`, [`hash`](#built-ins) and [`rank`](#built-ins). Pass behaviour for other ordering/fields and `scratch: &[T]` for storage.
- `T` covers numbers, vectors, `bool`, enums, IDs, views and structs of these (no structs with arrays, `T011`).
  In functions, structs and enums, `any` and `zeroed` accept an optional of a value type under the same rules as
  other values. Apply the conditions to the whole type. For example, `Loop?` for `id Loop: u32` starts as zeros,
  although `Loop` itself does not. Every layer of an optional must [start as zeros](#failure) for `zeroed`.
- An open `T?` can be passed, returned and read, including in a member. The body works with presence and value
  separately. The concrete type determines [how they fit in memory](layout.md#2-sizes-and-alignment).
  When `T` is `X?`, returning a `T` as `T?` gives a present row even for a missing value.
  So [a list of optionals](../cases/optional-elements.puck) distinguishes a missing index from a stored `none`.
- Views and structs holding them work when the function only moves values,
  as in `Lists.List([u8])`. Comparing or hashing such a `T`, even through a
  callee, would compare addresses (`T011`). `rank` in a function binds its callers in the same way. So does
  [`stack(x)`](#access) of a `T`: of a view it would copy the address and the length, and not the elements
  ([`T011`](../cases/refused/T011-copied-elsewhere.puck)).
  Stored views must outlive the [storage](#proofs-and-lifetimes).
- Infer `T` from container elements, then values, then the expected result.
  Bare numbers and `none` supply no type. In `list.push(none)` the list supplies it. A result-only `T` needs a typed destination
  such as `let x: &[Part] = w.zeros(n)` (`T041`).
- `where T in zeroed` restricts to types that [start as zeros](#failure), enabling [`alloc`](#memory-from-a-source) (`any` cannot call `alloc` or `resize` or pass `T` to `zeroed`, `T011`/`T049`).
- Multiple open parameters such as `where K in any, V in any` resolve independently.
  Only [facts](#facts) may accompany them. The body is checked once.
  A property uses `T = u32`. Each version depends on the types supplied, including their ranges and optional
  layers. Two values of the same size can have different patterns for `none`.
- Generic structs and enums work as ordinary state, save and export types, as in
  `orders: Queues.Queue(Order, 8)` from [Queues](../src/std/collections/queues.puck).
- A call fixes the open types. A memory contract applies to every specialization.

On a struct or an enum the list of parameters follows the closing brace. Each parameter must occur in a member or
payload (`T040`). The type of a payload can say what fills a parameter. A variant with no payload needs the type
from its place (`T041`).

```puck
export enum Found { there(T) gone } where T in any
export enum Pushed { made(I) no_room no_ids } where I in id
fn none_of() -> Found(u32) { return .gone }

let answer = Found.there(7u32)
let missing: Found(u32) = .gone
```

Each filled type obeys the [payload rules](#10-exports-enums-and-flag-sets). For example, `Found([u8])` would store
a view (`T026`), even if the only value made is `.gone`. The same rule applies inside a function that leaves the
type open, at the call that fills it.

### A number that a type takes

A struct or enum can take whole numbers, beside types or without one. For example,
`enum Place { here(u32 in 0..N) away } where N in 1..=64` gives `Place(8)` a payload from 0 to 7.
The `where` gives each number its range, from one constant to
another, up to 4294967295:

```puck
export const most: u32 = 256

export struct Queue {
  count: u32 in 0..=N = 0
  items: [T; N]
  empty: T
} where T in any, N in 1..=most

export fn push(to: &Queue(T, N), item: T) -> bool where T in any, N in 1..=most {
  let count = to.count
  if count >= N { return false }
  to.items[count] = item
  to.count = count + 1
  return true
}

state { orders: Queue(Order, 32) }
```

- `Queue(Order, 32)` is an ordinary struct with an array of 32. It lies in state, in other structs, in arrays and in a
  frame, and is saved, copied and compared as one. `Queue(Order, 64)` is another type. Going from one to the other in a
  plan [changes the array length and the range of the count](layout.md#7-zeroing-and-what-migrations-derive).
- In brackets stands a number, the name of a constant or, where a number is left open, a formula of these with
  `+ - * / %`, `min` and `max`: `Queue(T, 2 * N)`. It is worked out as the type is made, so nothing may come out below
  zero (`T040`).
- Such a formula has a name if a function returns it and does nothing else, in any module, and takes unsigned whole
  numbers: `words: [u64; BitWords.words_for(count = N)]`, and `at: u32 in 0..words_for(N)`. It is the formula itself, also
  in code, so what is proved of one is known of the other.
- The number can say how many elements an array has, a view shows or `stack` makes room for, where a range ends and how a
  member begins: `words: [u64; (N + 63) / 64]`, `of: [u8; N]`, `stack([u32; N])`, `number: u32 in 0..N`,
  `at: u32 in 0..N = N - 1`. In code and in facts `N` is a `u64` that nobody assigns.
- The body is checked once, for every number of the range. What is so of all of them needs no proof: `items[0]`, and
  `words[number / 64]` for a `number` below `N`. What fails for one is refused, as `items[1]` if `N` can be 1.
- Arguments determine `N` by the lengths and limits in their types, then the expected result (`T041`). A number outside
  its range is refused at the call (`R015`), also one that the caller has left open itself.
- An array whose length is left open is written one element at a time (`T049`): no copy, no fill and no constructor.
  `==` compares two of them as it does any others, and [`stack(x)`](#access) makes a copy of one in the frame. A
  `u32 in 0..N?` is a result or a member, and code that leaves `N` open keeps a `u32?` in its place (`T049`).
- A property stands for `N = 100`, or the nearest number that is allowed. Each number has code of its
  own.

**Bits that are used.** A member of a struct can say how many bits of an array of unsigned whole numbers it uses, from the
lowest one of the first element on:

```puck
export struct Set { words: [u64; (N + 63) / 64] bits N } where N in 1..=4096
```

The array has just the elements that this many bits take, for every `N` that is allowed, and begins with no bit past them
(`T051`). The clause stands behind the type and the value of a member, before `from` and `as`. It changes nothing for
the code, which can write any bit. It is for a save: an edit from `Set(100)` to `Set(70)` keeps both words, and without
the clause nobody would see that the numbers from 70 on are gone. With it that is a [shorter
array](layout.md#7-zeroing-and-what-migrations-derive). In a `migrate` a struct that uses fewer bits is another type.

### Values as JSON

[Json](../src/std/text/json.puck) reads and writes a value of any type by the type alone:

```puck
struct Item { id: u32 name: [u8] price: fixed64 in 0..=1000 is_new: bool = false as "is-new" }
```

```puck
let r = stack(Json.Reader(text = text))
if not r.read(&item) { return r.message(&line) }   // 1:20: /price: `price` takes a number in 0..=1000, and this is -1
let is_written = w.write(item)
```

- `Json.read`, `read_next`, `write` and `write_canonical`, and `JsonSupplies.read_in`, `read_next_in`, `text_of` and
  `canonical_of` leave their type open in `data`. They have no body. The compiler writes a function of Puck for each type
  that a module asks for and checks it with the module, so it is proved and runs like any other code. No other module can
  leave a type open so (`T040`), and a body with an open type cannot call them.
- `as "text"` as the last part of a member or a variant is its name in JSON.
  `enum Event as "kind" { ... }` puts the name of the variant into the member `kind` of an object.
- A type of which a part has no form is refused where it is asked for (`T011`). A module gives its type a form of its own
  by the functions `read_json` and `write_json`. [The contract](json.md#types) has all forms.

**Constants from a file.** `file("page.txt")` is the text of a file, and only a constant can be that. The name goes from
the folder of the source down. `Json.constant` reads the value of a constant from such a file or from a text in quotes:

```puck
export const page: [u8] = file("page.txt")
const levels: [Level] = Json.constant(file("levels.json"))
```

The file is read while the module is checked, by the same rules, and it is a part of what the module is made from: whoever
changes it makes the program anew. A mistake in it is told at the constant with its line and column in the file
(`T001`), and a file that is not there is `N004`.

### Match

`match` runs one of its arms. Over an enum an arm names one or more variants
([section 10](#10-exports-enums-and-flag-sets)). Over a whole number it names
numbers, constants and ranges, written as in a loop or a type:

```puck
fn length_of(op: u8) -> u32 {
  match op {
    0x00, 0x76 { return 1 }
    0x40..=0x7F { return 1 }
    0xC0.. { return 3 }
    else { return 2 }
  }
}
```

- Each number that can come has an arm (`A010`), and no number has two (`A014`).
  What can come is the [range](#how-the-checker-infers-ranges) of the value there: `op >> 6` of a `u8` needs arms
  for `0` to `3`.
- An arm that no such number leads to is refused (`A015`).
- A number can be worked out by a call, as in `least(i32)..=-1` and `greatest(u8)`.
  An arm of a name with one other name in brackets is read as a variant and its
  value, so `(greatest(T))` needs brackets around it (`T039`).
- `else` takes the rest. It stands last, and takes at least one variant or one
  number (`A012`).
- To be told of a variant that is added later, leave the `else` out: then every
  variant has an arm (`A010`). [`puckc ask`](../src/puckc/README.md#what-a-program-uses)
  of an enum or a variant lists each `else` that takes it.
- In an arm the value lies between the least and the greatest number that leads
  there: in the second one above `op - 0x40` needs no check.
- The order of the other arms changes nothing in what a `match` does. It can change its cost, since a `match` with
  [few runs of numbers](#many-ways-from-one-number) asks for one arm after the other.

Text, `bool` and fixed-point numbers have no arms (`T030`).

### Many ways from one number

Code that goes one of many ways by a number is one jump through a table, or a few comparisons with a jump each,
whichever [costs less](../src/compiler/native/isel.puck). A `match` and a chain of `if` are alike in this:

```puck
fn by_match(op: u8, x: u32) -> u32 {
  match op & 7 {
    0 { return x }
    1 { return ~x }
    2 { return x / 3 }
    3 { return x / 5 }
    4 { return x / 7 }
    5 { return x / 9 }
    6 { return x / 11 }
    7 { return 0 }
  }
}
fn by_chain(op: u8, x: u32) -> u32 {
  let k = op & 7
  if k == 0 { return x } else if k == 1 { return ~x } else if k == 2 { return x / 3 } else if k == 3 { return x / 5 }
  else if k == 4 { return x / 7 } else if k == 5 { return x / 9 } else if k == 6 { return x / 11 }
  return 0
}
```

- A run is a stretch of numbers in a row that lead to one arm, the numbers past the last one that is named among them.
  On x86-64 it is a table from 12 runs on outside a loop, and from 7 in a loop. With fewer, the arms are asked for one
  after the other, in the order in which they are written, but that the arm of the greatest numbers comes last: a
  processor learns such questions better than one jump to many places. ARM64 has no table and always asks so.
- An `if` that asks for one number, in front of a `match` over the same value, stays a question of its own in front of
  what the `match` becomes. So an author who knows that one number comes far more often than the others asks for it
  there.
- Every question that goes into it compares one and the same whole number of up to 64 bits with constants, by `==`, `!=`, `<`
  and the like, with up to 256 of them joined by `and`, `or` and `not`. The first question about anything else ends it, as
  does a call, a write or a loop between two questions, and what stands behind that can be a table of its own.
  A number that two arms both work out does not end it if working it out cannot fail: it is worked out ahead. An
  arithmetic that claims to fit, shared that way, does.
- A table has all numbers from the first one that is named to the last one, up to twelve for each stretch, though always up
  to 256 and never more than 65,519. If numbers that lie [far off](../cases/jumps-through-tables.puck) make it longer than
  that, the whole search stays comparisons, one after the other as they are written.
- One comparison stands in front of the table, whatever a type or a [claim](pir.md#312-one-of-many-ways) says of the
  number.
- If the number that is asked for is the element of a constant table with up to 4,096 of them, or one of a few constants
  that questions in front give, the jump goes by the number behind that: one load or one jump less. Nothing else is
  looked through, and questions in front only if nobody else reads what they give.
- A choice that only gives one of a few numbers has no jump at all.
- In a loop each arm that goes on with the next turn has the jump to the next arm for itself, as the loop of an interpreter
  is written by hand elsewhere: a processor guesses it by the arm that it stands in. The code grows by what stands between
  the end of the loop and the jump, once for each arm. A Zen 2 learns a guest's loop of up to about
  [a thousand instructions](../spec/guestloops.puck) so. Of a longer one it guesses many jumps wrong, and there
  comparisons would take less.

Shaders have comparisons alone.

### A match as a value

`match` yields the chosen arm's last expression. It can stand wherever
`if ... then ... else` can: as an [operand, an argument, a condition or a
member](../cases/match-in-an-expression.puck), and means the same there. It runs
where it stands and works out once what it asks. The place says its type. If it
says none, whole numbers have in both spellings the widest type that a way has, and
a number without one goes with it or, if that does not hold it, is
[refused](../cases/refused/T002-ways-without-a-place.puck) (`T002`). All else has the type
of the first arm that names one. Constants and the numbers of a type exclude it (`E002`).

An arm can end with another `match`, or with an `if` that has an `else`. Their
arms end in the same way, to [any depth](../cases/matches-in-arms.puck).

An arm can have statements before its value. In the middle of an expression
those run before all of it. So only names and numbers may stand in front of the
`match`, no `and`, `or`, `if` or condition may decide whether it runs, and the
statements neither change a variable nor leave (`T022`). When the `match` supplies
the whole statement value, also with an `else` behind it, they may do all of that,
and an arm may `return`, `break` or `continue` instead of giving a value.
Where such an arm gives a fixed-point number, it is rounded there.
What an [`else`](#failure) around the `match` covers is the value that each arm ends in.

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

### An `if let` as a value

`if let y = x then a else b` gives `a`, where `y` is what `x` holds, and `b` where it holds nothing or something in it
[fails](#failure). It stands [wherever `if c then a else b` can](../cases/if-let-as-a-value.puck), also behind an `else`,
and only the way that is taken is worked out. `y` is known in `a` alone. Where neither the place nor `a` says a type, that
of `b` counts.

```puck
let goal = if let t = flock[id] then t.at else here
let size = if let w = width then w else if let h = height then h else 1
```

### Queries

`count`, `sum`, `any`, `all`, `min`, `max`, `first`, `first_position` and `positions` take a loop (range, array, view, or population) with optional `where` and block:

```puck
let moored = count(for b in boats where b.moored)
let tonnage = sum(for b in boats where b.moored { b.cargo })
let alert = any(for b in boats where b.distress)
let open = all(for d in depths { d >= 4 })
let deepest = max(for (id, b) in boats where not b.moored { b.draft }) else 0
let boat = first(for b in boats where b.moored) else { return }
let at = first_position(for k in keys where k == key) else { return }
let name = first(for r in known where r.text == text { r.meant }) else ""
```

- Without a block, the step value is the loop item (`sum(for i in 0..8)` is 28).
- `count` yields `u32` up to max steps and takes no block (`T018`). `any` defaults `false`, `all` defaults `true` (and requires a block). `sum` requires the max-step total to fit its element type (`R001`). `min`/`max` yield `T?` (`none` if empty).
- `first` stops at the first item that `where` picks and yields `T?` (`none` if there is none). The block runs once, for that item. `where` is required, since a condition in the block would be the result (`T018`). The result cannot itself be `none` (`T032`) or stay in memory, as members with arrays do: give their ID or index (`T011`). A counter keeps its bounds, so for `at` from `first(for i in 0..length(keys) where ...)`, `keys[at]` needs no check.
- `first_position` stops there too and yields the item's position in the list as `u32?`, or as the integer type of its destination. It counts from the start of the list that the loop names: in `keys[10..]`, a match at `keys[10]` has position 0. `keys[at]` above needs no check, and a function that promises `where result < length(keys)` can return the position. `where` is required and a block is not allowed (`T018`). It needs an array or view: a range gives its number through `first`, and a population its ID, `first(for (id, b) in boats where b.moored { id })` (`T018`).
- `positions` says of each step whether `where` picks it, as a number with a bit for each, the first one lowest. The loop
  has 8, 16, 32 or 64 steps, and the result is a `u8`, `u16`, `u32` or `u64`. `where` is required and a block is not
  allowed (`T018`). See [blocks](#blocks).
- `where` facts hold inside the block. Queries are forbidden in constants and shaders (`E002`).

### Operators and loops

Precedence (low to high): `or`, `and`, `not`, comparisons (`== != < <= > >=`), `|`, `^`, `&`, `<< >>`, `+ -`, `* / %`, unary `- ~`.
Comparisons do not chain. Parenthesize `and` inside `or` and mixed bitwise/arithmetic operators. `and`, `or`, and `if c then a else b` short-circuit.

**Exact width.** In comparisons, indices, slice ends, before `else` and
when filling a destination, scalar integer expressions evaluate exactly
through `+ - * / % & >>`, negation, `sum`, `min`, `max`, `clamp`, `abs`, `if` and `match`.
The limit is 128 bits, or 256 with a [256-bit](#integers-of-256-bits)
operand or destination. Comparisons and `else` bounds can use up to
512 bits for sums, differences and products, even across signedness (`R001` beyond).
Shaders accept single integers proved to fit but lack exact intermediates.

A **place** is a result, argument, member, assignment target, binding,
constant element, typed vector lane or typed loop bound. Only the final
value must fit. For `u8`, `heat = max(heat - 180, 0)` works. Otherwise
handle failure with `else` (`R001`). A call has its declared result type.

On every processor, `min(a, b)` of two `float32` is `a` where `a < b` and else `b`, and `max(a, b)` is `a` where
`a > b` and else `b`, lane by lane in vectors: where one is no number, and for `0.0` beside `-0.0`, both give `b`, with
[its bits as they are](../cases/the-least-of-a-float-that-is-no-number.puck). So `clamp(x, lo, hi)` of an `x` that is
no number is `min(lo, hi)`.

An untyped binding takes the operand type. Mixed operands, branches,
`min`, `max` and `clamp` use a wider enclosing type when available.
Incompatible types such as `u32` and `i32` need conversion (`T001`).
A shift count can have any integer type, also beside lanes, without affecting
result width. A bare number that a variable count shifts takes its type from
the place or from what stands beside it. With neither, as in
`let bit = 1 << n`, it is an `i32` like any other bare number.

`sat` saturates one operation to the type bounds. Its operands must fit.
It accepts `+ - *`, a quotient of whole numbers, `sum`, negation, `abs`, conversions, `round` and `floor`, and of
`unit64` also a quotient and a `sqrt`.

A quotient of whole numbers leaves its type in one case, the least number of a signed type by -1. There `a / b` needs
proof that the case cannot come (`R003`) or an `else`, `a % b` is 0, and `sat(a / b)` and `sat(a /= b)` give the greatest
number, lane by lane too. A shader has no number past its type, so there the quotient has to fit also inside `sat`.
`sat` does nothing about a divisor of 0: prove it away or write `sat(a / b) else 0`.

A `sat` around a whole number that the ranges show to fit is told (`T019`) and stops nothing, as a quotient without a
sign always does. A function for several types or lane counts is not told this.

A `fixed64` has no `sat` (`T019`). Around a formula of `unit64` it rounds that and stops at the
ends of the type before the rest goes on: `a * sat(w * 3)` is at most twice `a` in magnitude.
A quotient and a root round inside of a formula. Where the ranges let one lie past
[-2, 2) it is [refused](../cases/refused/R007-unit64.puck) (`R007`), as is any quotient by a `unit64`
that can be next to 0: an `else` is for the divisor 0 alone. `sat(w / u)` gives the end of the type
[instead](../cases/unit64-ends.puck), and `fixed64(w) / fixed64(u)` the whole. What the place expects
does not reach into that `sat`.

`wrap` truncates a scalar integer result to the destination width or the
widest operand. Inner arithmetic stays exact until another wrap or
conversion. In `wrap(wrap(a + b) / 2)` the sum truncates before division.
A conversion in it truncates as well, so `wrap(u8(x) + 1)` gives 45 for an `x` of 300. In front of an `else` it still
[has to fit](../cases/a-wrap-around-an-else.puck): `wrap(u8(x) else 3)` gives 3.
A `wrap` around one value (a name, a member or an element) cuts nothing where the destination holds every value of
its type or where there is no destination, as beside a comparison, and is [refused](../cases/refused/T057-kept.puck)
(`T057`); for a `T?` the destination is `T`. Leave it out, or say the type to cut to in it: `wrap(u64(x)) == most`
[cuts a signed `x`](../cases/refused/T057-compared.puck). A `wrap` around anything else
[is left as it is](../cases/a-wrap-that-may-cut.puck), also around a name that stands for a sum which nothing has
fitted, and in a function for listed types.
Integer vectors and shaders wrap each operation. See [fixed formulas](arithmetic.md#fixed-formulas)
for `wrap` on `unit64`. Only `add` and `sub` take a wrapping mode on
`unit64` in [PIR](pir.md).

Constants follow the same rules even when a sum, difference or product
exceeds 256 bits. For example, with `const m: u128 = greatest(u128)`,
`wrap(m * m)` gives 1 and `sat(m * m)` gives `m`.

`sat`, `~`, `<<` and a nested `wrap` use operand width, even through an
untyped binding. A name or a variable with a written type, and a member, says the width for whoever reads the value by
it, and for nobody else: not for an untyped binding of the same value, nor for the same operation written without one.
By a variable count, `<<` keeps the low bits of that width. Implicit widening requires proof that the result fits
or agrees with the wider computation (`T050`). A loop that changes a variable without a written type
[hides no cut](../cases/refused/T050-loops.puck) from what widens it behind the loop. Widen an operand in
`wrap(u64(a) * b) / c` or explicitly widen the result in `u64(wrap(a * b))`.

For the high half of a product of two `u64` or two `u128` values, use
`mul_wide(a, b) >> 64` or `mul_wide(a, b) >> 128` respectively.

`for i in a..b` counts up to but excludes `b`, in the endpoint type, defaulting to `u32`
or `i32` for negative endpoints. `for i in a..=b` includes `b`. It takes no turns if `a > b`.
After the turn with `i == b` it ends without incrementing `i`, even on `continue`.
So `for i: u8 in 0..=255` takes 256 turns and the counter stays a `u8`.

`for d in depths` reads array, view or
constant table elements in order, including rows with text and tuples. A view is
taken once, where the loop begins, with its address and its length: what the body, or a call in it, then puts
[into the place](../cases/views-that-a-loop-replaces.puck) where the view was changes nothing for the turns that follow.
Use an index to write, obtain the position or visit structs with arrays (`T048`).

A list written in the loop, as in `for n in [3, 5, 8]`, is evaluated once before the first turn.
The loop variable can give the elements their type, as in `for n: u8 in []`. Otherwise, as in
`stack([3, 5, 8])`, the first element with a type supplies it. Bare whole numbers default to
`u32`, or `i32` with a leading minus on any element. An empty list needs a type (`T011`).

Counted loops need `bound N` if they could exceed 2³² − 1 iterations.
A `while` needs a bound unless its [script](#scripts) waits on every path
or node code specifies `unbounded`. A bound is at most 2³² − 1.
Attempting another iteration faults or takes `bound 64 else { return none }`.
The turns before it ran, and a loop that leaves by itself in time attempts none.

#### Blocks

A block is a view of 8, 16, 32 or 64 whole numbers, such as `text[at..][0..32]`. The source says its length, never the
processor, so a program gives the same everywhere. Three operations and an ordinary `for` go over all of it at once.

```puck
module Squeezing

const classes: [u8; 16] = [0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 0, 0, 1, 0, 0]

/// Writes [block] without its blanks to the front of [to], and returns how many bytes that are.
fn squeezed(to: &[u8; 32], block: [u8; 32]) -> u32 in 0..=32 {
  let ends = positions(for b in block where b < 16 and look_up(classes, b & 15) == 1)
  let spaces = positions(for b in block where b == ' ')
  return pack(to, block, ~(ends | spaces))
}

example {
  let to = stack([u8; 32])
  squeezed(to = &to, block = "a line with blanks,\n\tof 32 bytes") == 25 and to[0..25] == "alinewithblanks,of32bytes"
}
```

- `positions(for b in block where c)` is a [query](#queries). Its number is a set as
  [BitWords](../src/std/collections/bitwords.puck) has them: `tzcnt` finds the first place, `popcount` counts them and
  `bits & (bits - 1)` drops the lowest. All elements are compared at once where the condition asks numbers of the
  block, of its neighbours as in `text[i + 2]`, and of `look_up` in constant tables, by comparisons, `min`, `max`, sums,
  differences and bits, whose values an element has room for on the way, or a constant more or less. A condition by the
  place `i` itself, a table of more than 16 and a loop of its own stay one after the other, and so does a loop that is
  written in [code of a node](pir.md#310-byte-loops) itself: put it into a function that does nothing else.
- `look_up(table, k)` gives the byte `k` of a `[u8; 16]`. It is `table[k]` for a table that one instruction can hold
  (`T018`), and `k` is proved to be in `0..=15` (`R005`), also before an `else`: `b & 15`, or `b >> 4` of a `u8`. Outside of
  that processors differ. Over a block, a constant table is read for 32 bytes at once.
- `pack(to, from, chosen)` writes the elements of `from` whose bits `chosen` has to the front of `to`, in their order, and
  zeros behind them. It returns how many there are, a `u32`. Both views have the same 8, 16, 32 or 64 whole numbers of
  up to 64 bits, whose type has no range (`T018`), and `chosen` has a bit for each. All of `from` is read before anything is
  written, so the two can overlap.

A loop over a block does the rest: `for i in 0..32 { out[i] = classes[block[i] >> 4] }`. Loops of whole blocks, with turns
that do not depend on each other, run in [lanes](pir.md#310-byte-loops). They
[also](../cases/block-loops.puck) read the bytes before, as `text[i - 1]` beside `text[i]`, hold sums with `sat`, and add two
neighbouring bytes that each count so often, as `d[2 * i] * 10 + d[2 * i + 1]` does.

#### Integers of 256 bits

`u256` and `i256` require an explicit type such as `let n: u256 = a * b`.
They have no vectors, shaders, loop counters, enum backing types or `where` facts.
Constants and ranges can use all 256 bits, as in `x: u256 in 1 << 255..`.
The [ends of a range](../src/compiler/edges.puck) are exact up to 2²⁶², so
that of any sum, difference or double of two such numbers is known. What goes
further fits no type.

### Built-ins

Type names convert values. A vector type given one scalar broadcasts it
once (`fixed64x3(r)`, `u32xN(seed)`). Calls never broadcast implicitly.
See [arithmetic](arithmetic.md) for numeric results, including
[`unit_vector`](arithmetic.md#vectors) and [wide products](arithmetic.md#3-integers).

`add_carry` and `sub_borrow` take `a`, `b` and a boolean `carry` or `borrow`.

`bit_matrix(x, matrix)` multiplies each byte of `u64` `x` by the 8×8 GF(2) bit-matrix in `u64` `matrix` (outside `gpu`
code, see [arithmetic](arithmetic.md#3-integers) and [PIR](pir.md#35-integers-of-128-bits-and-longer-ones)).

`fault("the wheel is gone")` [ends the program with its words](#failure). It stands where a value of any type is due
and gives none, and on a line of its own.

`hash(x)` returns a deterministic `u64` for [open types](#a-type-left-open)
without views. It ignores struct padding. `hash(x, seed)` overrides the
zero seed with any `u64`. For bytes use [MulCrc.hash](../src/std/hashing/mul_crc.puck).
The compiler needs that module among its inputs (`N004`) even though `hash` needs no import.
Shaders cannot hash (`E003`).

`rank(x)` returns a `u64` with the order of the type of `x`: `a < b` exactly when `rank(a) < rank(b)`. It takes integers of
up to 64 bits, `fixed32`, `fixed64`, `unit64`, `bool`, enums without payload, by their numbers, and open types. The least
signed integer and the least `unit64` have rank 0, but not the least [`fixed64` or `fixed32`](arithmetic.md#3-integers).
Wider integers, floats, flags, structs and views have none (`T011`): there a function
needs a rule, which it can [take as a block](#a-block-that-a-call-can-leave-out). Shaders have no `rank` (`E003`).

For a table of 2^k slots take the highest k bits. Only the high 32 bits are mixed.
Compare the keys themselves. Limit how many keys a stranger can send, even with
a secret seed. Results can change with std. For a digest to keep or compare,
take `Xxh128` or, where someone could gain by a collision, `Sha256`.

`clamp(x)` uses the destination's inclusive lane bounds or the type limits.
For parameter or view-length bounds, prove the range nonempty.

For scalars, `sum(e)`, `all(e)` and `any(e)` reduce to `(e)` before typing,
bounds checks and rounding. Module declarations can shadow them.

`v[k]` reads a lane. Prove the index in range (`R005`) or supply `else`.
Write by name (`v.x = 3`, `N011`). Equality compares all lanes or members
and can broadcast scalars (`v != 0`). So `v == 0` asks whether all lanes are 0 and `v != 0` whether any is not,
`a != b` whether some lane differs, `any(a == b)` whether some lane is the same and `all(a != b)` whether none is.
Each asks a `u64x4` or a `u32x4` as a whole, in a few instructions of the processor. A view in a struct value compares
by length and contents, as on its own. Ordered vector comparisons need
`all(a <= b)` or `any(a <= b)`.

Write `struct S without == { ... }` when comparing all members makes no sense.
Then `==`, `!=` and `hash` refuse an `S` or a value containing one (`T011`).
Use the module's comparison function, such as `IdSets.equals`, or compare the members that matter.

Constant tables accept nested lists, fixed-length byte strings and
comprehensions. In a typed constant a block yields the last expression
on each path. Untyped constants refuse blocks (`T022`).
For an array the block ends with a view of as many elements, such as that of a `stack` array which it, or a function that
it hands the array to, [has filled in any order](../cases/constants-filled-by-a-function.puck). Such a block gives at
most 65,536 numbers, those of arrays within arrays counted one by one (`T016`).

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
- Tables infer length, so `length(rails)` is constant for `const rails: [Rail] = [...]`.
  Private tables can infer element type too.
- With an enum in the place of the length a constant table has an element for each variant, and the list names them as
  a struct names its members: `const prices: [u32; Item] = [soup = 3, bread = 5]`. Each variant stands there once
  (`T016`, `N002`), in any order, so another order in the enum changes nothing. `puckc format` keeps the order of the
  list. One without names is refused (`T033`). `puckc check --fix` names what stands there in the order of the numbers.
  A value of the enum reads the table, `prices[item]`, and always finds an element. No number does (`T001`). The enum
  holds no payloads, and its numbers go from 0 on without a gap.
- A struct or state field `of: [u32; Color]` has one element for each variant under the same rules.
  A `Color` reads or writes it directly, as in `wrap(t.of[c] += 1)`. The elements lie in variant order.
- A table of numbers or payload-free enums can be shown as a view. [One of structs](../cases/refused/T011-table-of-structs.puck)
  cannot (`T011`): the numbers of each member lie together, so that a read takes only the member that it names, and
  no element lies anywhere as a whole. Go over it with `for`, read `rails[i]`, or hand a function a block that does.
- Text constants and table fields such as `text: [u8]` give views.
  `keywords[i].text == w` compares lengths and bytes. Both views need the
  same element type without padding, floats or nested views (`T011`).
  Unequal fixed lengths give `R011`. The compiler may call
  `Views.equals` from std for this, and `Views.equal_secret` for views of secrets, so that module has to be
  among its inputs even without an import.
- A constant row can hold a list of numbers or payload-free enums.
  In `Recipe(name = "bread", needs = [.flour, .water])`, `needs: [Item]`
  can differ in length across rows. Such a list can be [another
  constant](../cases/rows-of-each-number.puck), as in `const all: [[i8]; 2] = [a, b]`.

Shader functions run lane-wise: `sqrt` (0 below 0), `fract`, `smoothstep(from, to, x)`, `pow(x, y)` (`x >= 0`), `exp`, `sin_turns`, `cos_turns`, `angle_turns` (device rounding, angles in turns), and `sat(floor(x))` and `sat(round(x))`, which give `i32` or `u32`.
A floating-point overload immediately follows its fixed-point function with identical names and `float32` replacing fixed-point types.

### What makes a constant

A constant can call functions of its module and of others, and hand them tables as
views or blocks. The limit is 4,194,304 steps for a value. The elements that a
loop in a list gives can take 16 times as many together, and past that each has the limit by itself. All of it runs in the compiler, and only the value
stays: none of these functions is in the image of a module for it. So a world keeps, as a constant, the
[table of a pattern](../src/std/text/patterntables.puck) that [Patterns](../src/std/text/patterns.puck) made of its text, and matches by it in a tick.

The value is the same on every machine that compiles it. A run ends without one (`A004`) at
[what would differ](../cases/refused/A004-not-everywhere.puck): `time_stamp()`, `core_cycles()`, a step that gives a
`float32` that is no number, and a call of a foreign function, so also of the system. `cpuid` and `xcr0` find no
feature there. An address there is one of the compiler's memory for that run, and a number made of it
means nothing while the program runs.

A program that is built needs no constant for that. Where all arguments of a call are known, `Decimals.read("0.1", 0)`
in a body is worked out [as well](../cases/known-calls-in-bodies.puck), under the same limit and with the same value.
Nothing is said where that fails, and the call stays: when it takes more steps, has more than 65,536 calls, 4 MiB of
buffers or 2 MiB of other values open at once, ends at a `fault` or gives a `float32` that is no number. Only `--trace`
tells how many calls there were of either kind, and their steps. It also stays if the function, or one that it calls, asks the processor or a clock, calls a foreign
function, is [`discrete`](#functions-that-stay-calls), works with a secret, reads or writes a cell, or compares, stores
or makes a number of an address. So a constant says that the value has to be there, and a call says only what it is.
What an `example`, a `property` or an `identity` calls itself always runs, since that is what it tries.

### Random draws

`random sea` declares a stateless [Philox source](arithmetic.md#4-random-draws).

```puck
import Random
random sea
random land timeless
random spray from foam
state { die: u32 = 1 }
tick { die = Random.below(draw = next_random(sea), n = 6) + 1 }
```

`next_random(sea)` counts from zero for each run of `begin`, `tick` or a
[script](#scripts) without a receiver. `random_at(sea, j)` takes a `u32` index. Both give a
uniform `u32`. A timeless source takes only `random_at` with a `u64` index
and repeats across ticks and blocks. Receiver scripts use
`next_random` with [separate counters](arithmetic.md#4-random-draws)
for per-tick draws.

Use one form per source (`T042`). Only `begin`, `tick` and scripts draw
(`E005`). A rename with `from` keeps the oldest name and thus the stream.
Within a block the checker rejects possible index collisions (`R019`).
It tracks linear combinations of constants and loop counters, treating
block parameters as counters and ignoring conditions. A block that its callee can [run twice with the same
values](../cases/refused/R019-a-block-run-twice.puck) draws each of its indexes twice: by two calls with one value, or in
turns of a loop that do not change it. A call that hands the block on runs it as its callee does, with the constants
and parameters that the callee gives it. A value that the callee works out is not known there, and where two runs or
two turns hang on one, they [count as the same](../cases/refused/R019-a-block-handed-on-twice.puck). A way that leaves,
two ways of one choice, and ways of
`if`s whose conditions cannot both hold (a truth value and its `not`, or a comparison of numbers and its opposite)
[run it once](../cases/draws-in-blocks-that-run-once.puck). Indices `4 * i + k`
with `k in 0..4` share a Philox block, as do four aligned sequential draws. In examples and properties,
`begin` uses tick 1 and successive ticks start at 1.

## 5. Node and host code

An `unsafe fn` asks the caller to keep a memory contract. A function taking or returning a bare
`ptr` has such a contract. An ordinary function can use `unsafe { ... }` around an expression or
statements where it can guarantee the contract itself. A caller of that function needs no permission.
A nested scope grants nothing to the surrounding call or to the next statement. Checks on types,
ranges and effects still apply. A missing scope is `E012`. Review the contract before applying a fix.

```puck
unsafe fn read(p: ptr) -> u32 { return load(u32, p) }

fn first_word(words: [u32]) -> u32? {
  if length(words) == 0 { return none }
  return unsafe { read(p = address(words)) }
}
```

Use a memory scope for pointers, `null`, taking addresses, `view_from_pointer`, foreign calls,
cells, atomics, ordered accesses, `keep_stores` and making or changing a `Memory.Source`.
Write declarations as `unsafe { cell context }` or enclose a foreign declaration the same way.
The writer answers for the validity, lifetime, alignment, aliasing and secrecy of the memory
accessed there. The ordinary rules apply again outside.

A world reaches no function of effect `node` (`W013`). A node entry lists in `takes` each other
module whose `node` functions it reaches. This includes calls through other functions. The check
starts at image entries and follows the specialized code. What only [makes a constant](#what-makes-a-constant)
leaves no call. The effect comes from operations such as foreign calls, converting an address to
or from a number, cells, atomic accesses and clocks. A memory scope by itself has no effect.
Clocks require no memory contract.

An ordinary view requires that no other thread write the bytes during use. A cell, an atomic
operation, memory reached from an external pointer or exposed to foreign code can have other
writers. Repeated reads there need not agree. A state shared in this way cannot promise a state fact.

### Memory and processors

- `view_as([u8], words)` views whole unrestricted integers as bytes without copying. To go back,
  `view_as([u32], bytes)` requires proof that the address is aligned and the byte count covers
  whole elements. Keep the original extent for that proof. A read-only view stays read-only.
- `function_entry(f)` gives an opaque callable entry. Pass it to a callback parameter or to the
  system. It gives no number to inspect or store. An ordinary callback type cannot hide an unsafe
  contract. See [the examples](../cases/unsafe-scopes.puck).

- `ptr` converts to/from `u64`; `null` is 0. `p + n` and `p - n` move by `n` bytes (any integer type). `stack(64)` allocates a zeroed buffer ([1 MiB max each](#access); entire x86-64 frame must fit signed 32-bit bytes).
- `Seat(p)` views struct at `p`; `address(w.name)` takes member address; `size(Seat)` returns [layout byte size](layout.md#2-sizes-and-alignment); the declaration `unsafe { cell context }` makes a [data cell](abi.md#7-the-data-import-cell), whose address is `address(context)`. It has 64 bytes, and what a function reads, writes or shows [from that address](../cases/refused/E020-cells.puck) ends within them (`E020`). Of an address that comes from a parameter, a `var` or memory the checker does not know this.
- `atomic_exchange(u64, p, x)`, `atomic_add(u32, p, x)`, `atomic_and(u64, p, x)`, `atomic_or(u64, p, x)`, `atomic_xor(u64, p, x)` and `atomic_compare_exchange(u64, at = p, expected = e, value = x)` change a `u32` or a `u64` in one step for all threads and give what was there. See [PIR atomics](pir.md#34-words-that-threads-share).
- `load_acquire(u32, p)` reads and `store_release(u32, p, x)` writes a word that threads share: an aligned `u8`, `u16`, `u32` or `u64`, or an enum or flags stored in one (`T024`). **Plain loads and stores have no order for another thread**, on any processor: two stores can be seen in either order, and two loads can be done in either order. An aligned word of up to 8 bytes is read and written as one, and that is all. Order comes from these two and from the atomic steps alone. A writer fills its data with plain stores and then says so with `store_release` of one word; a reader that finds this with `load_acquire` sees the data behind it. [PIR](pir.md#34-words-that-threads-share) has what each step promises: to write one word and then look at another that a second thread writes, take an atomic step and then `load_acquire`, on both sides. A plain load can come too early even behind an atomic step. Both require `unsafe` and make the function `node`.
- `u32x4` loads/stores 16 unaligned little-endian bytes; operators and `bswap` are lane-wise.
- CPU `u64x4` supports load/store, `+`, `^`, `&`, `|`, `~`, constant shifts, `clamp`, broadcast (`u64x4(n)`), lanes in another order (`(v.y, v.x, v.w, v.z)`) or cast one by one, and `*` (both inputs proved `< 2³²` per lane). Calls using `u64x4` must inline.
`keep_stores(p)` keeps every store in front of it to what the address `p` leads to, as if somebody read it all there. Otherwise a function may leave out what it writes to a buffer of its own that nobody reads again, and zeros over a secret are such stores: [Secrets](../src/std/net/secrets.puck) wipes and erases with it. It takes no instruction, and makes the function `node`.

`erase(&v)` writes zeros over all that a view shows, in any module, and no pass leaves them out, whoever reads them
afterwards. So zeros have to be [a value](../cases/refused/SEC08-no-zero.puck) of its elements (`SEC08`). A buffer of `stack(...)` whose type holds a [secret](secrets.md) needs no call: it is erased before every return.
`reveal(x)` gives a secret as a public value, a whole number of up to 64 bits, a truth value or a view of whole numbers.
It stays a call in the machine code, so each place where a secret becomes public can be found there.

`pause()` lets a little time pass and leaves its core to the thread beside it: call it in a loop that waits for another thread. It makes the function `node`. In the interpreter and in WebAssembly [no time passes](pir.md#36-steps-not-every-processor-has).

`time_stamp()` reads the processor's time-stamp counter as a `u64` (`rdtsc`), with an `lfence` on each side, so that all before it is done and nothing behind it has begun: the difference of two of them is the time between them in ticks of that counter, which are not cycles of the core where its frequency changes. It is for programs that measure, such as [sametime](../tools/sametime/sametime.puck), and makes the function `node`. On ARM64 it is the counter of the system, which can give the same number twice. The interpreter and a page of the web give 0.

`core_cycles()` reads in the same way the counter of the cycles that the core ran (APERF, by `rdpru`), which a processor of AMD has from Zen 2 on: guard it with CPUID leaf 8000_0008h, `ebx` bit 4, since it faults elsewhere. Where the clock of a core slows down or speeds up, the time-stamp counter goes on as before and this one follows the core, so it tells what the core did and not how long that took.
Guard `cpuid`, `xcr0`, and SHA steps with [feature checks](pir.md#36-steps-not-every-processor-has) and host calls with the [HostTable check](abi.md#5-the-hosttable-v1). `const gamepad: [u8; 32] = layout(Gamepads.Gamepad)` names the hash of a seat's layout.

### Foreign calls

`entry` takes Windows PEB or Linux `argc` address and returns the exit code.
`foreign win64` / `foreign sysv` blocks with a library declare imports (supporting `as "symbol"`, `version "GLIBC_2.34"`, trailing `...` for scalars/bools/pointers). Only programs, platform impls, and library importers declare fixed conventions or call `host.sym`.
Without a library, pass target first as `at = p` (`at` reserved). `foreign c` uses platform C convention; `foreign puck` uses mapped export convention. `address(f)` gives local address or inbound thunk. Match scalars exactly. See [ABI §2](abi.md).

## 6. Arrays and references

State arrays `[T; N]` may nest and hold structs; arrays and structs containing them stay in place. Maps use `[[u8; wide]; tall]`, indexed `map[y][x]`.

- Members use explicit defaults or zero where valid, and `none` for a `T?`. A constructor
  may omit defaulted members. State can omit initialized fields. `stack(T)` initializes defaults, whereas
  [`alloc`](#memory-from-a-source) supplies zero bytes and writes start values only into elements that do not
  [start as zeros](#failure).
- A default is a value of the member's type, and [`0` is no value of a struct](../cases/refused/near-zero-for-a-struct.puck)
  (`T001`). A member of a struct type, or an array of structs, that is to
  [begin as its type says](../cases/a-struct-begins-as-its-type-says.puck) has no default. A state field of a struct
  with a member that has none needs a value (`A003`), which a constructor says, as in `Seat(score = 0)`.
- A view member accepts only an empty default, such as `bare: [u8] = ""`
  or `was: [[u8]] = []`. Other defaults lack storage (`A004`).
- Array-free element types accept full `N`-element table literals (rows of `u8` accept exact-length strings), one number for every element (`stock: [u8; 3] = 5`), or constant table names.
- Assignment copies arrays, fixed-length views, and structs containing arrays (embedded views forbid copying). What is read is what was there before the first write, also where two views of one array overlap. Only [`migrate`](#2-migration) copies populations, with their IDs: an array of structs that hold one is [refused](../cases/refused/T048-an-array-of-populations-copied.puck) as one such struct is (`T048`), and [begins anew](../cases/arrays-of-populations-begin-anew.puck) by a list of structs or by one for every element. Equality also forbids floats, vectors, addresses, and padding.
- `camps[i] = Camp(gold = 9)` resets an array-holding struct in place (stopping its scripts, invalidating its population IDs; RHS evaluates before writes). Single values fill arrays (`grid = 0`).
- `own = State()` (or `state = State(...)` in `tick`/`begin`/scripts) resets the whole state without re-running `begin`; scripts stop (a self-resetting script stops at its next `wait`) and populations empty.
- Parameters `w: World` / `w: &World` (and blocks) pass array-holding structs by address without copying. Ticks may pass state structs by ref only if they contain an array or live in one (`&cars[i]`).
- Across modules use `&Seat` for exported structs and `ptr` for private ones (including `&State`). See [worlds](#8-worlds) and [lifetimes](#proofs-and-lifetimes).

### Ids

An id names a row. The checker keeps its type apart from plain numbers and every other id type.
A module declares each such type:

```puck
module Values

/// Names a row in an id list.
export id Value: u32 with IdLists, IdRanges, IdSets

export struct Step { gives: Value? takes: Value? }
```

`Value` is stored in one number of the type behind the colon, `u8`, `u16` or `u32`, counted from 1. The type can say
the greatest number, as in `u32 in 1..=64`, and else it is the greatest of the type. No id is 0. Only the declaring
module and those behind `with` make an id from a number:

| Form | Meaning |
|---|---|
| `Value.named(number = n)` | `Value?`: the id with that number, `none` for 0 and above the greatest |

[IdLists](../src/std/collections/idlists.puck) makes ids on push and when reading text.
[IdRanges](../src/std/collections/idranges.puck) and [IdSets](../src/std/collections/idsets.puck) make them when
walking consecutive ids or set members. [IdMaps](../src/std/collections/idmaps.puck) uses ids it receives, so it
needs no place behind `with`. Include only the modules whose id-making functions you use; omitting one reports `T055`
naming the missing module. A dot call looks up the function in the module declaring the receiver's type.
What every module can do with an id:

| Form | Meaning |
|---|---|
| `v.number` | the number, from 1, of the type that stores the id. It is read and never written |
| `a == b`, `a != b` | whether both name the same row, also beside a `Value?` |
| `hash(a)` | [as of any value](#built-ins) |
| `rank(a)` | `u64`, the number: ids are ordered by their making. For a fixed order and for printing |

Nothing else: no arithmetic and no order by `<` (`T054`: take the `rank`), no `u32(a)` and no `Value(n)`, no index
of a list, view or array, no count and no end of a range, no `min`, `max` or `sum`, and no `match`. Making an id where
the module may not is told as `T055`. Code gets to a row by the id list that made its id.

An id is one type for all id lists that it names rows of: `Values.Value` goes into any id list of `Value`. Where two
number spaces exist side by side, each has its own id type, and a function of the owner leads from one to the other.

A bare `Value` has no start value, since no row is 0: a struct holds `Value?` or gives the member a value, and
[`alloc`](#memory-from-a-source) makes none. `Value?` is one number of the same size, with `none` as 0.

`where I in id` leaves an id type open, so that an id list can be written once. `I?` is one number with `none` as 0
whichever id fills `I`, so generic structs, parameters and views hold it as any other value, unlike the `T?` of
[another open type](#a-type-left-open). A function over `I` compares, hashes and ranks its ids and reads `v.number`,
a `u32` there. It can also use `I.named(number = n)`, and then each call with an id whose declaration does not name the
module of the function is refused (`T055`), also through other generic functions.

A state keeps ids as it keeps their numbers: in a field, a struct, an array or a population, and `Id?` is 0 where it is
`none`. An id in a state means something only beside the state of the list that gave it. The checker does not prove
that the two are kept together.

Between worlds an id stands in an export, an input, a question and an answer. Both sides have to name the same id type,
by its module, its name and its number: a port that brings another is refused (`T009`). JSON carries none, since who
reads it would make one of a number (`T056`), and bytes are not read as one (`T031`).

An [edit](#2-migration) carries an id into its own type, also where that now counts to more, is stored in more bytes or
became `Id?`. Into another id type or a plain number, from a plain number, and into a lower greatest number it does not,
since the number would name another row (`LAY08`), also for local play, which holds no id into a range. An id type is
known by the names of its module and itself, so a new name of either makes it another. A `migrate` does such a change
through a function that the module of the ids exports, since `named` is private to it. That function takes the
old value as it is where the type of its name still counts no less and is stored in as many bytes. Of any old id
`number` and `rank` give the number. No module behind `with` makes ids of an old type: the state does not say which were
named.

### Populations

`flock: [Sheep; ..=200]` stores up to 200 live `Sheep` (starts empty):

| Form | Meaning |
|---|---|
| `flock.Id` | an [id](#ids) with a generation, for fields, params, structs, answers |
| `flock.add(s)` | `flock.Id?` (`none` if full; bare statement drops result, or asserts room in `example`) |
| `flock.remove(id)` | `bool`, whether it was live |
| `flock.clear()` | removes all |
| `flock.count` | live count |
| `flock.slot(id)` | `u32?`, the slot that `id` names, `none` of `none` |
| `flock[id]`, `&flock[id]` | member, or fails via `else`/`if let` if gone |
| `for sheep in flock` | iterate live members |
| `for (id, sheep) in &flock` | iterate with ID for mutation |

- `property(of: flock, id: flock.Id)` (or `&flock`) generates populations and IDs (`[none, Sheep(...)]` shows empty slots).
- IDs default to `none`. Only `add` and iteration produce member IDs.
  A `flock.Id` has no members. `flock.slot(id)` is below capacity, also of a member that is gone, so that a table
  beside the population can have a row for each slot. [Slot reuse](layout.md#3-pools-handles-generations)
  cannot revive a removed member's ID.
- In passes, `if let s = shown(flock[n])` interpolates only the same live member.
- Loops visit members live at entry in slot order and skip additions.
  Removal invalidates all member references for that population (`E014`).
- Members may have [scripts](#scripts), hold arrays (making them non-copyable refs invalidated by removal or owner-input calls), and hold nested populations (one level deep, no scripts in inner members, `T048`).
- Structs in state may hold populations (`Camp.army.Id`, `of: &Camp.army`; non-copyable whole, reset via `camps[i] = Camp()`; members may have scripts). Local populations (`var units: [Unit; ..=8]`) live on the stack with private ID type and no scripts (`T048`).
- Functions accept populations by field name (`of: flock`, `of: &flock`). Handed blocks cannot add/remove in passed populations (`T036`).
- Capacity is at most 1,048,576. Members cannot contain views. Cross-world
  questions zero world-local IDs such as `Pond.fish.Id`.
- See [pool migration](layout.md#3-pools-handles-generations) for resizing.
  `migrate` permits `add`, `remove`, `&flock[id]` and whole-population moves
  such as `camp.army = old.army`.

## 7. Nodes

A node declares an `entry` instance exporting [`run`](abi.md#entry-points), its system, and the images that supply
its services. Its `takes` list names modules permitted to run node functions. A derived node inherits its base's
instances and can replace a binding. See [Windows](../src/os/win/node.puck), [Linux](../src/os/linux/node.puck)
and [Web](../src/os/web/node.puck).
`worlds` caps concurrent worlds. `retiring` limits admission during reclamation.
The [required pools](../src/compiler/worlds.puck) are `code`, `gpu`, `scratch`,
`staging` and `worlds`. See [pool lifetimes](budget.md#5-node-pools-and-admission)
for the additional `saves` pool.

## 8. Worlds

Worlds and nodes share a namespace. A world declares a tick rate dividing 50,400, seats, module instances, and a [budget](budget.md).
An instance is the name of a module with its inputs in parentheses, `Ferry(helm = gamepad)`, or `Lamps()` without any.
Bind inputs by name; give repeated instances distinct names, as in `left: Lamp(on = gamepad)`; rename with `from` to preserve state.
`begin` and `tick` see state, inputs, and constants; writes persist immediately. See [tick order](plan.md#5-one-tick-in-order).

**For the machine.** The machine that shows a world reads what this exports as `sound`, `mouse`, `over`, `datagrams`,
`commands`, `haptics` and more
([types and meaning](input.md#8-what-a-world-asks-of-the-machine), `W018`).

**Owner inputs.** `input keys: Keys` binds an earlier instance. With
`export state` another instance can read fields directly or use
`shown(keys.key)`. Owner calls pass `&State` implicitly, run immediately
and cannot return views. In the owner's tick, an `&state` call must fill
a statement, condition or right side. It invalidates state-field proofs.

**Number inputs.** A world can override `input speed: fixed64 in 0..=10 = 1.5`
with a literal or exported constant. Without a default it must supply one.
Numbers, vectors, booleans and payload-free enums qualify. Checking uses
the declared range. Lengths, ranges and constants cannot depend on the input. No input is a `ptr`: an address means nothing in another run.

### Data

`data book` in a world binds the input `book: [u8]` of an instance (`Reader(book = book)`) to a file or words that the
player gives, such as a level or a font. It is read-only and empty if nothing is given. It stays the same while a run
lasts, and the next run can be given something else. [Tick inputs](input.md#2-tickinput) name it by its digest, so a
replay needs the same bytes, and [is refused without them](input.md#data-of-a-replay). State cannot hold a view of it.
Count the bytes that a tick reads as untrusted: `data[at..][0..4] else ...`.

An element of data is a number of which every bit pattern is a value: `u8` or `i8`, and no `bool` or
`u8 in 0..=3` ([`T031`](../cases/refused/T031-data.puck)). A [plan](plan.md) has no layout for data, so nothing
holds the bytes to a range where they arrive. Ask in the tick: `if c < 4 { ... }`.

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
- `wait n` suspends for `n` ticks (`n >= 1`). `wait n seconds` rounds to the
  nearest tick, ties up, with a minimum of one tick (60 Hz in examples).
  A module does not know its rate, so seconds are checked at 50,400 ticks each: they go up to 85,217, less than
  a day (`R015`). Ticks go up to 4,294,967,295.
  `wait until c` starts testing next tick and tests once each tick until `c` holds.
  If a block in a `wait until` or `until` condition writes a script variable, the next test sees the new value,
  even when the condition was false.
- `knock(at = 2)` (or `own.knock(...)` in `&State` fn) schedules start after this tick's `tick` block (or next tick if the turn of `knock` is over). Restarting resets it. `begin` may start scripts. Nothing else starts one, and the check remarks on a script that its module never starts (`E018`).
- Due scripts run after `tick` (even on early return) in declaration order. `knock.stop()` stops externally; `return` stops internally. Scripts cannot start/stop themselves except population-member scripts (`E016`).
- `knock.running` works anywhere; `knock.ticks_left` works outside functions. Passes read `shown(knock.running)` and `shown(knock.ticks_left)`.
- A returning script (`script knock(...) -> bool`) must return on every path (`A007`); `knock.answer` is `none` until return, then holds the result until restart or `stop()`.
- `until c { ... } else { ... }` or `until 3 seconds { ... }` checks on entry
  and every tick spent waiting inside. When the condition holds or time expires,
  control leaves even nested loops for the `else`. Normal completion skips it.
  The outermost expired `until` wins. Condition locals need types (`A013`).
  While waiting inside, `ticks_left` is 1.
- A first parameter `car: &Car` gives each array element a script,
  as in `cars[i].ride(to = 3)`. Scripts run in array order with separate draws.
  Assignment of `Car()` stops a script. Copying carries its progress.
  Such structs cannot cross worlds or live in optionals or enums.
- Population scripts run in slot order. In
  `script graze(id: flock.Id, sheep: &Sheep, ...)` the ID is optional for a
  single population. Who goes on is settled before the first member does: a
  start or restart from a script of the same name takes effect next tick,
  whatever the slots. One from `tick` or a script declared earlier begins
  this tick. A dead ID
  ignores starts and stops and reports `false` and zero. Removal ends the
  script. A self-removing script can continue to its next wait without the
  member (`E014`). Members cannot contain arrays of structs with scripts.
- One instance runs at a time. The wait point, deadline and live locals
  contribute to the state hash and survive saves and replay. Those locals need declared types (`A013`).
  What a script keeps of its parameters and locals is what a struct in its state can hold, a `T?` among them: no view
  and no reference (`T011` for a parameter, `A013` for a local). State proofs expire across a wait.
  Loop bounds count iterations per tick. A script has at most 254 waits, since which one it stands at is one byte of
  the state (`R013`). Only scripts wait (`E015`),
  outside callees, `else`, population loops and handed blocks.
- A `for` that waits keeps a number across the `wait`, and no view. Over numbers that is its counter, also one written
  `_`, and where it ends, each as any number of its integer type, so an edit that moves the loop's range keeps it. In
  each tick in which a script that stands in the loop goes on or asks a condition, the counter is held against the
  range: a constant start or end is the one that the source says now, and a variable end is the one that was kept, and
  of a variable start, which is not kept, only its declared type says how low it can be. Where the counter lies below
  the first number or past the last, also past what the declared types of the ends allow, the loop ends there, as
  `break` does, and no turn runs with that number. Over elements it is the position. What it goes over is then an array
  of a state or a constant, or of the member that a script runs on, named with no call (`items`, `camps[k].seen`,
  `items[0..count]`, a constant table). Any other is refused (`E015`), since a view cannot be kept across a `wait`. Such
  a loop asks for what it goes over again in each turn, and in each tick in which a script that stands in it goes on or
  asks a condition. `x` is a copy of the element as it is read then, so what `tick` wrote meanwhile is seen. The
  position goes on by one a turn. Where there is no element at it any more, as when `count` went down, the loop ends
  there, also in the middle of a turn. No reference into `x` is kept (`E015`); take the element by its position instead.
  A loop over a population cannot wait.
- Edits match waits by text excluding numbers and by occurrence order.
  Changing duration keeps the deadline. See [script migration](layout.md#7-zeroing-and-what-migrations-derive)
  for incompatible edits and explicit stops such as `migrate { knock.stop() }`.

### A state to try things on

`stack(State)` in the code of a module makes a state of its own on the stack, so that a search can
[try a move and throw it away](../cases/stack-state-in-tick.puck). It begins as its fields say, and `begin` does not run.
`tried = own` makes it what `own` is, with its populations, their IDs and what its scripts were doing, and from then on
the two are apart.

It is moved on by calling the functions of the module with `&tried`. `tick` and `begin` are what tests alone call. It is
never the world's: no tick runs its scripts, so starting or stopping one there only changes what it says. No pass shows
it, it is not hashed or saved, and it is gone when the function returns. What it holds reaches the world only by what
code assigns from it. An ID that `add` gave there names no member that the world can count on.

It counts against the [stack that a world has](budget.md) (`BUD07`). Only the module's own state can be made so
(`T026`).

### Ports

Worlds mutate only their own state. `export` exposes an instance's state field or function; `port` binds it to another world's input.

- **Read:** `export level = Tide.level` (requires `export state`) binds `input sea: fixed64?` (or `[fixed64; 4]?` read-only view, counting in reader `cpu` budget; no arrays inside exported structs). Yields `none` until the exporter completes a tick, or while it is [stopped](plan.md#a-tick-that-fails).
  A path through structs exports only the last field. For example, `export text = Book.maker.text`
  can supply `input text: [u8; 8]?` even though the surrounding struct holds an array.
- **Ask:** `export cast = Tide.cast` exposes a fn taking `&State` and `asker in 0..160` (assigned per asking slot; plain `u32` for local callers).

```puck
input net: Tide.cast                        // port net from tide.cast
tick {
  if let caught = net.answer { hold = sat(hold + caught) }
  if lowered and net.ask(size = 20) { casts = wrap(casts + 1) }
}
```

A pending question makes `net.waits` true and another `net.ask(...)` returns
`false`. Only the arrival tick sees `some` in `net.answer`. The last request
stays in `net.question`. Each place in `input rods: [Tide.cast; 40]` has its
own asker. A local port can use `stack(Tide.cast)` or `stack([Tide.cast; 40])`.

An exported script such as `export script carry(who: asker in 0..40, ...) -> bool`
answers on `return` (`N009`). It serves one asker at a time. A place can
change asker numbers between questions. Use a key in the question for
lasting player or party data. The [protocol](input.md#asking-for-a-function)
defines decision order, delivery and retries.

**One world per question.** Bind `input duels: [Duel.play; 8]` with
`port duels from new duel.play`. Each question [starts its own world](input.md#a-question-that-starts-a-world).

**One world per key.** In `world dungeon by party { ... export clear = Dungeon.clear }`
each exported function takes the same `party` parameter (`W016`). With
`port raids from dungeon.clear`, calls to `raids[i].ask(party = 7, room = 3)`
share party 7's world. Only worlds it starts can read its fields.
`world dungeon by party for 300 seconds` overrides the default 60 seconds
before [sleep](input.md#a-world-for-each-key).

**Transfer.** [Meadow](../worlds/meadow/meadow.puck) freezes an object
while waiting and drops it only on [acceptance](input.md#handing-a-thing-over).
With `seat gamepads from enter`, a question can [bring a player](input.md#players-who-go-over).
Seat and port lengths must match. The result is `bool` or `T?` (`W017`).

**Edits.** `export fish = Tide.cast from cast` preserves asker IDs.
See [switch order](input.md#under-an-edit) and [what survives](layout.md#7-zeroing-and-what-migrations-derive).

## 9. Interfaces

An interface declares a contract. Import it to use its functions, constants and types.
All implementations share the declared types. See [a contract with data](../cases/contract-data.puck).

```puck
interface Tides {
  fn height(at: u64) -> u32 in 0..=100 pure
}

module Still implements Tides
export fn height(at: u64) -> u32 in 0..=100 { return 50 }

module Gauge
import Tides
entry(start: ptr) -> u32 { return Tides.height(at = 0) }

program Coast { entry Gauge bind Tides = Still }
```

An implementation supplies each function by name, in any order. It may export additional declarations for callers
that import it directly. It must accept every permitted input and deliver the promised results. Effects may be
smaller. The default effect is `node`. Lifetime and safety requirements apply to the contract too.

A target supplies defaults. A program can replace a default once. A second instance with its own choice can be
named in the composition, as in [two file systems](../cases/contract-instances.puck). Within one image a binding
is a direct call. For a separate image, write `sea = image Still()` and `bind Tides = sea` in a world or node.
The caller relies on the contract at that boundary. [Image slots](plan.md#1-products-and-their-keys) follow
declaration order. A program made by `link` uses direct calls.

## 10. Exports, enums and flag sets

`export` exposes functions, constants, structs, enums, flag sets, and dependent types (qualified by module). Boundaries allow scalars, vectors, bools, pointers, enums, [views](#11-views), array-free structs of [all these](../cases/structs-with-views-across-modules.puck), and struct refs. A parameter can also be a struct with an array, which the function only reads.

An unnumbered enum has 1 to 256 variants, as in `enum At { shelf deck(u8 in 0..4) }`.
Use `At.shelf` without a type context and `.shelf` with one (`T037`). An enum can
[leave a type open](#a-type-left-open) in a payload.
Initialize state explicitly, as in
`rows: [[At; 4]; 2] = .shelf`. Equality compares variant and payload.
Variants have no order. A payload holds whole or fixed-point numbers, their vectors, booleans, enums
or structs or optionals of these. A [`match`](#match) names all variants, or has an `else` for the rest, and
can bind a payload with `deck(d)`.

During [migration](layout.md#7-zeroing-and-what-migrations-derive),
`slot(u8 in 0..4) from deck` keeps the payload and `shelf from deck()`
drops it. Keep `()` in later edits. `shelf(u8 = 5)` supplies a new payload.

A numbered enum such as `enum Exit: u32 { good = 0 refused = 1 }` converts
to and from its 8- to 64-bit backing integer. `Exit(n)` gives `Exit` for a
proved value and `Exit?` otherwise.

A flag set such as `flags Use: u32 { read = 1 write = 2 }` converts both ways
with its backing integer. It supports `| & ^ ~` within the type.
`retired execute = 4` reserves removed bits.

## 11. Views

### Access

`[T]` is read-only (recursively); `&[T]` is writable and converts to `[T]`. `[T; N]` and `&[T; N]` require length `N`. `length(v)` returns `u64` elements; `size(v)` returns bytes (max 2³² − 1).

- Slice with `v[..]`, `v[a..b]`, `v[a..=b]`, or `v[a..]` (nonnegative indices). Read-only unless `&v[..]` or writable context. Overlapping views see writes in statement order.
- `stack([T; N])` allocates a zeroed/defaulted writable buffer (dynamic lengths allowed when proved ≤ bound). `stack(Cursor)` allocates a struct in place (`&cursor`).
- A frame has a room for each thing that a function keeps there: what `stack(...)` makes, a list and a local array. One
  room takes at most 1 MiB, whether the source says its size or the code works it out
  ([`R008`](../cases/refused/R008-a-buffer-past-the-frame.puck),
  [a struct, a value and an array](../cases/refused/R008-a-room-past-the-frame.puck)): a thread that Windows begins has
  1 MiB of stack in all unless it is asked for more, so a larger one fits on no such thread. Take larger room from a
  [source](#memory-from-a-source), such as an arena over pages of the system. Of a type that is left open the size is not
  known here. A test has 64 MiB of stack on each system, so a room of a test
  [may take as much](../cases/a-buffer-in-a-test-block.puck), whether the source says its size or the code
  [works it out](../cases/a-buffer-by-a-count-in-a-test-block.puck).
- What all rooms of all calls that are open at once take, with what the calls take themselves, is known once there is
  code. A program for Windows or Linux is given at most 256 MiB, and one for
  [UEFI](uefi.md) 16 MiB, whatever system links it. So a program in which a function and what it calls can take more
  is not linked ([`R008`](../cases/a-chain-past-any-thread.puck), with the function and the bytes); a function that
  calls itself counts for as often as its `depth` lets it. Windows is asked for what the program takes. Linux gives the
  first thread what its user set for all programs, which nothing compares. A thread that the code starts has the stack
  that it asks for, which nothing compares with what runs on it. The code of a world has its
  [own limit](budget.md#who-is-admitted) (`BUD07`).
- `stack(value)` allocates and initializes a struct or list, even without
  defaults. `stack([a, b])` gives a writable `&[T; 2]`. Context can supply
  the element type, as in `let counts: &[u64] = stack([1, 2])`.
- `stack(x)` of a value `x` is new memory with a copy of `x`, which nobody else has: what is written to the
  one is not written to the other. Of a struct that is the struct. Of an array it is all of its elements, as a writable
  `&[T; N]`, also where `x` is only read: [a parameter `[T; N]` or `&[T; N]`, an array that `stack` made, an array
  member, an array in an array and a constant](../cases/stack-copies-an-array.puck), also where `N` is
  [a number that the function leaves open](../cases/stack-copies-for-every-length.puck). The length is known where the
  type of `x` says it, where `x` shows all of an array, as what `stack` gives does, and where it is a number in the
  code, as that of a text and of `x[1..3]`. A view of any other length is
  [refused](../cases/refused/near-stack-copies.puck) (`T011`), since room for a view would hold its address and its
  length, and the elements would stay those of `x`. Make room for the most that it shows and copy into it:
  `let room = stack([u32; 16])`, then `Views.copy_items(to = &room, from = x) else { return }`. A view that may be
  `none` is taken out first, with `else` or `if let` (`T011`). A view that is a member of a copied struct, or an element
  of a copied array or of a list, is copied as the view that it is, and
  [shows the same elements as before](../cases/a-stack-copy-stands-apart.puck). Elements that hold a writable view are
  not copied from an `x` that is only read (`N011`), and none that hold a population (`T048`), a question or a function.
  A constant table by an enum forms no view, and so no copy.
- For a read-only view use a list directly, as in `let items: [i64] = [5, 1, 4]`,
  `total(of = [a, 2, b])` or `Part(key = key, was = ["then", "before"])`. Elements determine an
  open `T` and evaluate in order in caller storage. Constant numbers may
  use module storage. Only `[]` can stand for a writable view. Shaders
  reject lists (`T011`).

Inside `unsafe`, `view_from_pointer([T], p, n)` checks byte count (caller guarantees validity/lifetime). `address(v)` recovers `ptr`. Integer views support unaligned little-endian `load` and `store` for ints, int vectors and flag sets. Read an enum as its number, as in `Exit(load(u32, v))`.

### Memory from a source

`alloc([T; n], &source)` is a zeroed writable view `&[T]` from a `Memory.Source` ([std](../src/std/README.md)), such as an arena's `source`. As it can fail, it stands before an `else` or in `if let`:

```puck
module Doubles
import Memory

/// Returns `items`, each twice as large, in memory from `from`, or `none` if that has no space.
export fn doubled(items: [u32], from: &Memory.Source) -> &[u64]? {
  let all = alloc([u64; length(items)], &from) else { return none }
  for i in 0..length(items) { all[i] = u64(items[i]) * 2 }
  return all
}
```

An allocation fails if the source lacks space or the byte count exceeds
2³² − 1. See [failure](#failure) for handling `none` (`T032`). Zero bytes must
represent a valid `T` (`A003`), so a view starts empty even inside a struct.
A source gives zeros, so where an element holds a `T?` whose `none` is not 0, `alloc` and `resize` then write the
[start value](#failure) of each element that they add.
`alloc` takes no initial values: for a struct without such a zero ask for
[`T?`](../cases/alloc-for-what-may-be-missing.puck), whose elements begin as `none`.

Stored views must outlive the function (`E011`). See [lifetimes](#proofs-and-lifetimes)
for how calls retain them.

`resize([T; n], &source, old)` resizes a view from the same source. `old` has to be the whole view
that this gave, and neither a part of it nor other memory, such as a `stack` array. The checker does
not refuse these yet: the rule is the caller's to keep. It keeps
the common prefix and zeros any new tail. Zero length frees the view.
Failure leaves `old` intact. A source that [gives its memory back](#functions-that-give-memory-back)
ends every view of it.

Only node code, and [what makes a constant](#what-makes-a-constant), can use `alloc` and `resize` (`E002`). An arena can use local
storage with `Arenas.over(of = &arena, memory = stack([u8; 1024]))`. Use `unsafe` to make or change a [Memory.Source](../src/std/memory/memory.puck). Any module can copy one, and can make one of
zeros, which has no functions: `alloc` and `resize` of that are a fault and not `none`.

### Failure

Handle unproved accesses, range checks, conversions such as `u8(n)`, divisors that can be zero,
`view_from_pointer` and `T?` calls with `if let` or `else`. On a binding or assignment the `else` block must
`return`, `break` or `continue`. A standalone call without a result can continue
after failure, as in `step(at = i) else { missed = true }`. `let _ = e` discards `T?`,
`alloc` or `resize` without `else`. Reads inside `e` still need proof.

An `else` answers for a divisor that is one number, also one that is written as a formula: `a / (b * c) else d` gives
`d` where `b * c` is exactly zero, so where `b` or `c` is, and nowhere else. A fixed-point divisor
[does not round](arithmetic.md#fixed-formulas) in front of the quotient. A divisor with several lanes needs proof.
A divisor that is always 0, however that comes about, goes to the `else` and is told (`T052`). Without an `else` it is
refused (`R002`).

A decimal that is no binary fraction makes a divisor finer than its type, and the division can take more than one word,
as in `x / (a + 0.01)`. Where the decimal alone is why, and the divisor is not
[taken apart](arithmetic.md#fixed-formulas), the checker tells it (`T053`) and stops nothing. A name with a type takes
the nearest step: `let least: fixed64 = 0.01`.

Conditions, returns and right operands of `and`, `or` and `then` require
proof. In bindings, assignments, returns and arguments, and as the last value of
a block or an arm, `a else b` supplies a lazy fallback, as in
`f(x = v[i] else 0)`. Parenthesize it elsewhere.
Where no place says a type and `a` is a view that can be written, `b` can be one that is only read, and the two are met
in a view that is only read, as the ways of an `if` are.
Before `else`, integers use [exact width](#operators-and-loops), also inside a conversion: `u8(a + b) else 0`. Vector
lanes still need proof except inside `sum`.
Where no place says a type, as for [an operand](../cases/else-as-an-operand.puck) or an untyped binding,
`a` must fit the type that it has without `else`: `x ^ (x + (if n > 3 then x else y) else y)` with `i8`
operands takes `y` where the sum fits no `i8`. The type of `n` does not count, nor that of what a call takes.
Operators without exact width need their operands in their type, so `(a + b) ^ c else 0` gives 0 if `a + b` does not fit.

An `if ... then ... else` is put in brackets before an `else` with a value, since the two could be read in two ways
(`S010`): `(if a then b else c) else d` is for both ways, and `if a then b else (c else d)` for the last one.
If a `match` or such an `if` stands before `else`, as all of the value or
[as a part of it](../cases/else-behind-a-match.puck), the `else` is for the value that each arm or way ends in, to any
depth. A number there is exact until the whole value has to fit, and whatever else fails there gives the fallback. That
holds for what a `T?` can hold. In a view, a reference or a floating-point number each arm needs its own proof.

```puck
let next: u32 = match op {
  0 { count + 1 }
  1 { v[count] }
  2 { count - by else 1 }      // This `else` decides for its arm.
  else {
    let half: u32 = count / by // Not covered: `by` must be proved not to be zero.
    half * 3
  }
} else 0
let rest: u32 = count - (match op { 0 { by + 1 } else { v[by] } }) else 0
```

Only that last value is covered. Statements before it must hold or have an `else` of their own.
An `else` behind what cannot fail is refused (`T032`), but not in a
function for several types or lane counts, where [another of them](../cases/else-for-some-types.puck) can need it.
An `else` whose question can never hold is told too (`T052`), since what stands behind the question is never reached.

`T?` holds a whole or fixed-point number, vector, `bool`, enum or a struct of these, or an [id](#ids). It defaults to
`none`.

**What it costs.** Where `T` is one number with a bit pattern to spare (a whole number with a range, a `bool`, an enum
without payloads or an id), `T?` is one number of the size and alignment of `T`, in memory and as a value:
`size([u32 in 0..9?; 4])` is 16. A value is stored as itself. `none` is 0 where 0 is no value of `T`, and else a pattern
that the width fixes: all bits set for a number without a sign, a `bool` and an enum over such a number, and the least
number for one with a sign. A `T` that uses that pattern too keeps a tag beside the value, as every other `T?` does and
that of a secret ([layout](layout.md#2-sizes-and-alignment)). `x == none` is one compare. So a range from 1 costs
nothing to start: write `u32 in 1..=n?` for an index that may be missing and counts from 1. A number that is a position
and counts from 0, such as `u32 in 0..n?`, is `0xFFFFFFFF` where there is none.

**An optional of an optional.** `T??` is none, or there with a `T?` that is none or holds a value. Source writes it, and
it arises where a type that is left open is itself a `T?`, as in the [answer](#scripts) of a script that gives one.
`none` is the outer one. A value of `T?` where a `T??` is due is there, whatever it holds, so
`let inner: u32? = none` and `let both: u32?? = inner` make the one that is there and holds none. `if let` takes off one
`?`. `T??` is one number of the size of `T` where `T` has two patterns to spare, and so on for each further `?`; past
that the outer `?` keeps a tag ([layout](layout.md#2-sizes-and-alignment)). `?` upon `?` counts towards the types that
may stand in each other (`R013`).

**Fresh memory holds the start value of its type.** A `T?` whose `none` is not 0 does not start as zeros, and neither
does what holds one: a struct, an array, or an enum in its variant numbered 0. The compiler writes `none` into the
state of a world as it starts, into `alloc` from a source and `stack`, and into what a
[constructor](#2-migration) leaves out. Where it has no place to write it, the type is refused:

- where zeros are taken as they are by [`where T in zeroed`](#a-type-left-open), such as `Supplies.zeros`, `Growable`
  and the lists that grow in them (`T011`);
- a view made over an address with `view_from_pointer`, and a struct read at an address (`T031`);
- a seat or a port whose record holds one (`T009`);
- an array that JSON reads into room of a supply.

A zero pattern for `none` needs no write. Check the inner layers too, even when the outer layer has a tag.
A contract that crosses a boundary writes its optional ranges from 1.

So views and references of `T?` with two ranges show different memory: neither goes where the other is due (`T001`).
A value of a narrower range, such as a `u32 in 0..=9?`, goes where a `u32?` is due. A function
can also give a view or a floating-point number that may be missing, as in `-> [T]?`, which its caller opens at once. Compare directly with `none` or compare a call with a value, as in
`previous_prime(n = 3) == 2`. Both sides run, in written order, also where the call gives `none`.
Unwrap before `match` (`T032`).

`fault("words")` says that a program cannot go on, and why:

```puck
let wheel = wheels[i] else { fault("there is no wheel there") }
return if wheel.is_whole then wheel else fault("the wheel is broken")
```

Nothing behind it is reached. No value is asked for there, what its condition rules out is known behind it, and a
statement behind it on the same way is refused (`A006`). Where a type is due it is of that type. Where none is due, as
in `let x = fault("..")`, there is no value to name.

The words are written out between quotes, on one line. A name or a value cannot stand there: the words lie in the data
of the program, and a `fault` costs no more where it is not reached than the other ways in which a program stops.
With the module and the function in front, as in `Cart.wheel faults: the wheel is broken`, they take at most 256 bytes
(`R008`).

- While a program runs it ends it as a loop past its `bound` does, and what is told has the words
  ([a linked program](executables.md#4-a-program-that-stops-itself)). In a world it is a
  [fault of the tick](input.md), and in a test the test fails with the words.
- While the compiler works out a constant it refuses the constant (`A016`), with the words, the function where the
  `fault` stands and the calls from the constant to it. A table or a call in a constant that can refuse it runs, also
  where the value of the constant is known without it.
- A shader cannot fault (`E003`).

**Equality and no order.** `a == b` of two optionals holds where both are `none` or both are the same value. Where they
are whole numbers or enums that are one number with the same `none`, that is one compare. What lies inside a value that
is `none`, or in a variant that an enum is not, is no part of what holds it: structs, arrays and enums are the same
however each came to have `none` there, and `hash` gives them one number. In memory it is zeros
([layout](layout.md#2-sizes-and-alignment)), so it makes no difference to [a state's hash](layout.md#9-the-state-hash)
either. What may be `none` has no order: `<`, `min`, `max`, `clamp` and sorting by them are refused (`T032`), and `else`
says what stands for `none`, as in
`(a else 0) < (b else 0)`.

### Proofs and lifetimes

Beyond [ranges](#how-the-checker-infers-ranges), the checker tracks `a + k <= b` between integer names and named view lengths (preserved by value-preserving casts; bind products/calls/lanes first).

- `let x = y + k` gives equality; `taken <= 4 - bag` gives `bag + taken <= 4`; bounds on `min`/`max`/`clamp` split and propagate; `a + b` is ≥ `a + low(b)` (`v[a..a + b]` has length `b` for `b >= 0`).
- Linear relations chain transitively and survive writes to intermediate names. Loop invariants hold if preserved across one iteration (including `break`/`continue` paths).
- For `low <= high`, `low + (high - low) / 2` and nonnegative `(low + high) / 2` stay in `[low, high]` (and `< high` if `low < high`).
- For `a, b >= 0`: `a / b`, `a % b`, `a >> n`, `a & b`, `a - b` are ≤ `a`; `a % b < b`; `(a & b) <= b`; `a / 2 < a` for `a > 0`; `(a * b) >> n <= b` when `a < 2ⁿ`.
- For `x >= 0` and a constant `k > 0`: `k * (x / k) <= x` and leaves out less than `k`, so `x / 8 * 8..x` has at most 7 turns (`for k in 0..n / 64` proves `k * 64 + 64 <= n`, and `n < 64 * length(v)` that [`n / 64` is an index](../cases/quotients-below-lengths.puck) of `v`; `>> 2` counts as `/ 4`).
- `let s = v[0..n]` gives `length(s) <= n` (slices keep length bounds for constant starts or same-base offsets like `v[n - 8..n]`). `wrap`/`sat` drop relations. `for` counters keep initial bounds inside the loop only.

References and fixed-length views bind as parameters or inferred locals.
Views can nest in structs within views. State, cells, foreign calls and
inputs exclude views, except an input that takes [data](#data) and what an array of a [port](#ports) shows.
[Constant tables](#built-ins) can supply static views.

Local buffers cannot escape through returns, stores or calls (`E011`).
Memory that an [arena](../src/std/memory/arenas.puck) or a
[buffer](../src/std/memory/buffers.puck) gives over such a buffer cannot either,
and no allocator of a caller may be left over one. In a block that is not found:
the memory counts as the function's until that returns.
The checker follows each parameter and its nested views through calls,
including cycles. It records which can reach a result, another parameter
or room. A temporary list in `w.said(form = "$ of $", with = [a, b])`
is safe if the function retains only the texts. Changed retention in an
export's [interface](plan.md#1-products-and-their-keys) invalidates callers.

A view cannot be read, written or handed on after its memory was given back
(`E019`). The checker follows views in structs, lists, optionals and blocks,
through loops, single arms and calls: a call also fails if its function reads
what it was handed after it gave that back. That is judged by what lay there at
the call, whatever the caller puts there behind it. What a function does where
it gives `true` or something is told apart from what it does where it does not,
also through `a and b` and `a or b`. So a function can take a block, hand it to
one that keeps it only where that says so, and
[give it back where it was refused](../cases/freed-on-a-failing-way.puck): no
caller sees that block
([`E019`](../cases/refused/E019-freed-on-a-failing-way.puck) where one can).
What a function puts into a
struct and gives back before it returns is over for its caller, and so is a
view that it copies there from a place of the struct whose memory had ended.
Memory that a function took counts from the call on: it ends with a reset to a
mark from before the call, and not with one to a mark from behind it. What a
block takes for a function that then goes back to a mark of its own ends in that
call, and what the function was handed is over for it once a block gave that
back. So is what the function took itself, if a block gives back the arena that it
is from and the function then reads it, hands it on or leaves it in a member
([`E019`](../cases/refused/E019-taken-ahead.puck)): it has to read it
[ahead of the block](../cases/taken-ahead.puck) or take it anew. A block that gives
a view hands it on, so that may not be over either, and the function has it until
a later run or its own reset gives that back. A block finds in a member what lies
there while it runs, and not what the function writes there
[behind it](../cases/renewed-behind-a-block.puck)
([`E019`](../cases/refused/E019-renewed-behind-a-block.puck)). So what a function
gives back only behind the last run is there [while one runs](../cases/lent-within-lent.puck),
and over [behind the call](../cases/refused/E019-behind-the-inner-block.puck). A block that runs again takes other memory than in the run before, also at
the same place in the code. So a view that the block left in a variable, or that
the function looked up behind one run, is over once a later run gave that back,
whatever lies in its place by then
([`E019`](../cases/refused/E019-held-over-runs.puck)). A function that looks a
member up [behind the last run](../cases/held-over-runs.puck) reads what that
left there, and not what lay there at the call. Where no run came, all is as it
[was before](../cases/blocks-that-run-again.puck). A way that leaves a member
unwritten behind the last run, as one that
[returns early](../cases/early-return-ahead-of-a-release.puck) or finds what it
looks for, leaves a run what lay there, and the caller what a block put there
([`E019`](../cases/refused/E019-early-return-ahead-of-a-release.puck)). A view
that is copied onto itself, or elsewhere and back, stays the same view. An
element `all[k]` is known to be put back only by the reference that changed
it: `let one = &all[k]`, then `one.text = new` and `one.text = was`
([`E019`](../cases/refused/E019-put-back-by-number.puck)). An `unsafe` call answers for the element numbers that it uses. In a
loop a `stack` buffer ends when a later turn makes it again. A struct that the
function makes shows nothing until something is put there. What a function
finds in a struct counts as what the other functions of the module put there,
in each struct of a row as in one alone. What may be one of several places, as
in `if c then &p.a else &p.b` or `all[k]`, counts as each of them until the
same condition is asked again. So what a function puts at `all[k]` lies at
each element for the functions that call it, beside what the row held, and
`all[1] = x` then makes that one element another view. Once each element was
written again, a loop over the row finds nothing of what it held. The rows
that such a row lies in stay known: `slots[1].texts[k]` is no element of
`slots[0].texts`. In one turn of a loop `all[k]` is one element: what is put
there is what is read there until its memory ends, whatever the row held. A
struct that is one of several is empty after a function that closes it and
makes it empty, whichever it is, and the others are as they were. The message
names the use, the place that ended the memory and the function that said so,
and if it follows from what members of a struct show of each other, the
function that puts it there. Copy what is still needed first, or take the view
again:

```puck
let first = alloc([u8; 16], &arena.source) else { return 0 }
let kept = first[0]
arena.reset(0)
return kept        // `first[0]` here is E019
```

It refuses only what it can trace. A view stays unchecked if it came through
an address or from a foreign function. A view can show any number of places.
Where a call is handed `all[k]` by a number that is not known, a reset to a
mark from before it ends nothing of what the call puts there. `ends of` ends
what the views in `of` show, for whoever shows it, also where `of` has a source
of its own. `ends of.source` ends what was taken from that source alone. Of a
struct with a source of its own, a call that is handed one of several, or one in
a row by a number that is not known, ends what the function put into the views
of each, and not what they showed when it was called.
What a function looks up behind a block and then puts elsewhere counts for its
caller as what lay there at the call.
`puckc check` names each function where it let go of a view. It can lose track
of a member, or of what lies more than four views deep, or reach a limit on
loops or calls. In what a function is handed, its callers tell memory apart up to
four views deep ([`E019`](../cases/refused/E019-over-views-of-a-caller.puck)), and
places in it up to two. What it puts further in can lie anywhere in the memory
that it puts it into
([`E019`](../cases/refused/E019-deep-in-what-is-handed.puck)). `link`, `compose` and
`run` leave that to `check`.
A [growing](../src/std/collections/growable.puck) list ends the views of its old
block where the struct around the source says in the default of that member that
it [`frees`](../src/std/memory/memory.puck), as a
[heap](../src/std/memory/heaps.puck) and a
[buffer](../src/std/memory/buffers.puck) do. Whoever gives a source a `resize` says there that it frees, or that it
`keeps` what lay there ([`E019`](../cases/refused/E019-a-silent-source.puck)). With an arena or a reserve they
stay while the block grows. `resize` ends the old view for any source,
unless the new count is proved to be no smaller than the old one: what a shorter
block gives back can be another one's at once
([`E019`](../cases/refused/E019-shrunk-blocks.puck)). That ends each view of the
block, also where only a part of it was handed over, and of the blocks that it
grew from or that grew from it, since these can lie in one place. A call that
gives a block back or shortens it does the same
([`E019`](../cases/refused/E019-shrunk-by-a-call.puck)). Where there was no
memory, the old view stays. A copy of a source, as a supply has it, does what the
source does that it was made of ([`E019`](../cases/refused/E019-grown-in-a-supply.puck)), also where
another function made it, if both lie in one struct
([`E019`](../cases/refused/E019-opened-elsewhere.puck)) or the caller hands over
the supply itself. Nothing is refused behind a copy of a source that is not
known. An element that is put back into its list counts as
the one that was there before. Inside `unsafe`, a reset to a number that is not
known to be a mark ends nothing.

Foreign and interface functions, functions taking pointers and
handed blocks count as keeping everything passed to them. A view keeps
its element type across a call, including inside another view or array.
`unsafe` code that reinterprets storage through `address` must ensure it lives
long enough.

`if let b = &brick[i]` / `match &key[k].at` bind struct payloads in place; any possible write to the enclosing enum/optional type, passing writable storage containing it, or calling/forwarding a handed block expires the ref (`E014`).

## Form

`puckc format` uses two-space indents and a soft limit of 120 columns.
Formatting an already formatted file leaves it unchanged.
A comment at the end of a line stays with the statement that it follows. Where a block that closed behind that statement
on the line is broken, the comment ends the statement's line and does not move behind the brace.
A `///` behind a line goes on in the lines below it that begin with `///` in its column, and they stay in that column.

## Documentation

`///` [documents](words.md#doc-comments) modules, exports, interface functions
and exported members, variants and state fields.

In either kind of comment, `[name]`, `[Module.name]` and `[Module.Struct.member]`
link to names in scope, including parameters and members. Links need no import.
Backticks or a following `(` suppress resolution. Unresolved links give `D002`.
In `///`, names containing `_` need links or backticks unless they are all capitals (`D003`).
`puckc rename`, `change` and `move` update links. `puckc ask` lists them.

For built-ins, `puckc ask` quotes prose
from this page and [arithmetic](arithmetic.md). It skips paragraphs starting
with a table, dash or code fence. See [pages](../cases/README.md#pages)
for the meaning of a `puck` fence.

A function, constant, script, `begin` or `tick` can have any number of
`property` and `example` blocks, followed by workloads. Each runs alone.
An example calling `property(...)` invokes the nearest preceding property.
Bodies allow `if`, `match`, `while`, `var` and early returns. Each condition
on a line by itself must hold. `return x == 0` checks and ends the block.
Reaching the end passes.

```puck
property(x: u32) {
  if x == 0 { return true }
  let h = half(x = x) else { return x % 2 == 1 }
  h < x
  h * 2 == x
}
```

`stack(State)` and `stack(Keys.State)` initialize defaults and run `begin`
unless called explicitly or the owner has inputs. Blocks can call concrete
modules, including node code. Host calls, libraries, cells, unbounded loops
and optional CPU instructions are unavailable (`X002`).

A property accepts whole and fixed-point numbers, vectors, booleans, enums, structs, optionals,
read-only views and [populations](#populations). The generator
makes the same inputs on every machine:

- Where there are at most 400 inputs, it tries each of them, whatever their types are and however
  long one takes. An `identity` with a `when` tries each of up to 65,536.
- Else it draws 400 at first. The numbers that the code names, and those beside them, come more
  often.
- Then the ends meet: all numbers at their least, at their greatest, at 0 and at 1, and each end
  of one beside those of the others. A lane, a member and the elements of a view count as numbers.
  A view is empty, full (40 elements) and between, and so is a population, which is full with all
  its places, up to 4096.
- Each of the first 12 numbers that the code names is all of one parameter, beside the ends of the
  others, in a view of one element, of two and in a full one.
- For views and numbers with few values, such as bytes, 400 more are drawn, of which a third is
  what the code names. An element of a view can be any number of its type.

In each of them a struct's `where` holds, so do not ask for it again. If fewer than 32 can be
made, the block fails (`X004`), except where all that there are were tried.
Steps of the interpreter say what is quick, so coverage does not
hang on the speed of the machine. Where these run out, the machine code goes on alone, and for a
block without any `check` says after how many inputs it stopped.

Machine code and WebAssembly have 10 seconds for each input, and for an `example`, unless the check goes by another
[effort](../src/compiler/effort.puck) (`test_seconds`): many times what a block that is right takes, so what takes
longer is taken not to end. All inputs of a block have 1800 seconds together, whatever that says: ten times what the
heaviest of this checkout takes as WebAssembly on an i5-8400. The block fails (`X004`) where either runs out. The
message says which it was, how many inputs held before, and for a single input which one.

Where there are more inputs than that, up to 8,388,608, and they are quick, native code tries each of them
behind the drawn ones, in one call that counts through them. This takes parameters that are whole or fixed-point
numbers of at most 64 bits, booleans, enums without data whose numbers follow one another, and vectors and
structs of these, all handed over by value and without a `where`. All inputs are quick where their number times
the steps that the interpreter took for one drawn input, on average, is at most 134,217,728. Steps are the same
on every machine, so coverage does not hang on the speed of one. A call of a block ends after 10 seconds, which
leaves each input of the most there are more than a microsecond. The interpreter and WebAssembly try the drawn
inputs alone: the interpreter gives a call up after 10,000,000 steps, and a page tries what the interpreter
does. The input that fails is told and made smaller as a drawn one is. `check` says for how many blocks that
held all inputs were tried. It also counts and names the blocks that held one way only, and then does not say that
all passed: those of which the interpreter did not finish one input, such as an `example` that it gave up, and those
whose machine code is reckoned to take more stack than a test has. Of a `property` or an `identity` that the
interpreter gave up behind some of its inputs, those ran both ways, since the machine code runs the drawn inputs in
the same order: `check` counts and names such blocks apart, and does not say of them either that all passed.
A file with one of all these is checked again each time.

Machine trials run
separately and can exercise both targets on a capable processor.
The interpreter explains failures.

The interpreter runs the instructions of SHA and AES on every processor. A block that meets one which the processor
of the check lacks is not run as machine code there, and `check` says how many blocks were not and for want of what.
Where the interpreter gives up such a block, nothing tries it to its end. That is no failure of the program: `check`
says in a sentence of its own how many blocks were not tried to their end, and for want of what.
Such a file is checked again each time.

A block may reach only what it is given. The interpreter stops where it leaves a view. Machine code runs
each input with a view or an array twice: these end where pages end that nothing lies behind, and then begin
where nothing lies in front of them. An access one byte outside is a fault there, also where it changes no
answer, and the block fails with its address, how far outside it is and the parameter. A buffer that the
block makes with `stack` lies among others in its frame, where nobody sees an access that leaves it.
[An unsafe block](../cases/loops-where-memory-ends.puck) can write to what it is given to try that.

A `property` or `identity` whose parameters have numbers of a `secret` type says what its functions may not tell. For
its first four inputs that can have other secrets the machine code for x86-64 runs twice more, one instruction at a
time: with the input, and with the same input but for its secrets, which are drawn anew, then all the same number, all
the least and all the greatest of their type. The two runs must take the same instructions, reach memory at the same
addresses, and give each instruction whose time depends on its operands the same ones, up to 20,000 instructions. A
difference fails the block (`X004`) with both inputs and the instruction, and is a fault of `puckc`, whose checks
accepted the code. What `reveal` gives is public: behind one that gives the two runs different numbers, or a view,
nothing is compared.

Neither the interpreter, WebAssembly nor ARM64 code is tried this way, and no block is where the system cannot run one
instruction at a time. `check` says how many blocks ran twice, and for how many the check did not run. It never counts
such a block as one that keeps its secrets. [A case](../cases/secrets-run-twice.puck) has such blocks.

### Mutation testing

`puckc mutate <path>` runs the module's `example`, `property` and `identity` blocks against one
mutation at a time. A mutant that passes those tests counts as missed only when the compiler
finds an input that makes the original and the mutant behave differently. Finding no such input
does not prove equivalence. See [mutation testing](../src/puckc/README.md#mutation-testing).

### What is the same

An `identity` block states expressions that have the same value. It stands
where a `property` can, and draws its parameters like one.

```puck
identity(x: u32) { gather2(x = spread2(x = x)) == x via spaced(x, 2) }

identity(a: T, b: T) {
  gcd(a = a, b = 0) => a
  gcd(a = a, b = b) == gcd(a = b, b = a)
}

identity(n: T) { wrap(n * inverse_mod_power_of_two(n = n)) => 1 when bits(T) <= 128 and n % 2 == 1 }
```

Each line is one identity, written like those of the
[built-in operators](../src/std/maths/operatorrules.puck). `left == right` holds both ways.
`left => right` says as well that the right side can take the place of the left,
and has to hold for [every input](#what-the-arrow-changes).
A condition stands behind `when`, at the end of the line, and both sides can rely
on it. A limit on one parameter belongs into its type, as in `to: T in 1..`.

Each version of the function is tried as a `property` is, but not that for `float32`. One `identity` has at most 16
lines with `when`, since a test notes for each whether its condition ever held (`R013`). A function can have several
`identity` blocks.

- Both sides must have the same value for each input that meets the condition (`X004`).
  At least 32 inputs must meet it, or one where all that there are were tried.
- A condition on the type alone, such as `bits(T) <= 128`, leaves the other versions of
  the function out. At least one version has to meet it.
- A line calls the function that it stands behind: on its left side if it has `=>`.
- The right side of `=>` calls fewer functions than the left, and repeats no
  name more often (`X011`). It may call as many if the function goes that the line stands
  behind, and each that comes stands above that in the module. So taking the right side for
  the left always ends, in whatever order and with the lines of whatever modules.
- A call of the function that says nothing else means the version that is tried:
  `low_mask(count = 0) => 0`. So it is in a `property` too.
- A use of a line with `=>` asks for the ranges of the parameters that the line names. It cannot ask whether
  a number is that of an enum. So the left side hands an enum, an optional or a struct
  with a `where` as it is to a function that takes that type, or the line is refused
  (`X011`): `price(s = s)` for a `Sort`, and not `price(x = u8(s))`.

#### Round trips

Two functions that undo each other are the identity `g(f(x)) == x`. A mistake
that both share does not show there. `via` says another way to the value in the
middle, which is what `f(x)` gives: the trial then compares that too, and tells
which of the two is wrong. The other way calls neither function, also not through
a helper (`X011`).

#### What the arrow changes

The compiler uses a line with `=>` where a call in
any module is its left side, in a program and in a world: `gcd(a = y, b = 0)`
becomes `y`.

A line that is wrong for one input in 2^64 would change a program there, and drawn
values do not show it. So a line with `=>` has to hold for every
input. There are three answers:

- It holds. The compiler proves it: both sides become the
  same code when it simplifies them, or [no input](../src/compiler/bit_proofs.puck) can
  give them different bits. Or the parameters have at most 65536 values together, such
  as one `u16` or two `u8`, and the interpreter tries them all within 2^25 steps. Of a
  struct with a `where` only the values that this allows count.
- It does not (`X004`). The search for a proof came to an input, and the code itself
  gives two values for it. The message shows this input.
- Nobody knows, and the line is refused (`X011`). The search ended at one of its limits,
  or met a step that it knows nothing of. The message says which. Write the line with
  `==`, which tries it and changes no code, or give the parameters ranges so small that
  every input can be tried.

A line has one answer for all versions of its function. If one version has no proof, no
version uses the line, and the message names those that have one. Leave the others out
with a condition on the type, and try them with a line of their own:

```puck
identity(x: T, to: T in 1..) {
  align_down(x = x, to = to) => x when bits(T) <= 128 and x % to == 0
  align_down(x = x, to = to) == x when bits(T) > 128 and x % to == 0
}
```

A line that is so can still make code worse. So the compiler
weighs both sides with its price model: as code of their
own for the baseline target, for each version of the function, over up to 400 inputs that
meet what stands behind `when`. Both sides are made for the numbers that a use has to show,
and for those that `when` leaves each parameter, as far as it compares one with a constant by
`<`, `<=`, `>`, `>=` or `==`, or joins such comparisons by `and`. The right side is refused
(`X011`) if it is worse than the
left one by more than a quarter in one of three things: the usual time, the longest time,
or the bytes of its code with that of what it still calls. A quarter is how far a price may
be from what a Steam Deck measures. Less than a cycle (0.29 ns) or 16 bytes never counts,
since the model cannot tell such code apart. A time for which no limit is known is more than
any other: that of a loop whose turns no case counted and whose limit is a million or more.
The cases count how often each branch goes which way and each loop turns, if 32 of them meet
the condition. With fewer, both ways count alike and a loop as long as its limit allows. The
message has both prices. A side that cannot be made or priced, as where the model has no price
for one of its instructions, is a fault of the compiler: the check fails and says so, and says
nothing against the line. With `==` the
line stays true and tried, and changes no code:

```puck
identity(a: u32) {
  small(a = a) => (a << 29) >> 29
  small(a = a) == a % 1000003 % 8 when a < 1000
}
```

The longest time knows nothing of `when`, and a side is made for any input: what `when` promises of
a number is not in its code, but where a step cannot be made without it, as for a divisor or a shift
count. The prices are the same on every machine, and
follow from the code of the two sides alone: no other line changes them. They change with
the price model. What is known of a line is known for one compiler, so the first check with
another model weighs each line of the library and of the worlds again, and one that is
clearly worse now is told as any mistake. Whoever changes the model mends it with that
change. For that the difference has to grow past the margin, which a small correction does
not do to a line that pays.

This is decided whenever the module of the line is checked. `run`, `build`, `compose` and
`link` decide it too, for each function that the program has. It goes by the source alone. The limits count steps and gates, never time,
so every machine makes the same code.

`puckc check` tells a line that nothing shows to hold, and asks the same of the
[rules of the built-in operators](../src/std/maths/operatorrules.puck).

What a line gives is what the code as written gives. `why`, the checker in constants and
the trial of blocks run that code, and the machine code has the right sides in it.

A module that implements an interface can use its lines in its own code. The interface
says nothing of them. A line that calls through an interface is refused with
`=>`, since another program can have another module there.

The compiler uses a line before it puts functions into each other, and only where:

- The left side is made of calls and operators alone. The right side can have choices,
  and loops with a limit, such as a division of 256 bits.
- Nothing but the time can differ. Every function that the line calls works with
  values alone, does not call itself, has a limit for each loop, and has no step
  that can end the program, such as a loop with a `bound` that it could reach.
- What stands behind `when`, and what the types of the parameters say, is known at that
  place: by its numbers, by the ranges of its values, or since an `if`
  around it, or one in front of it that returns, asked the same. Where a function on the left side
  takes a parameter as it is, or a member of a struct without a `where`, its type has been asked there and needs no
  proof, and nothing is asked of a number that the left side does not hand over. A line that ties one parameter to
  another is refused (`X011`), as is one with another limit that no range says, such as that of a vector or of a number
  of more than 64 bits.
- More calls go than come, or as many where the line has as many on both sides. What the
  left side worked out may be read elsewhere, and then stays.
- The right side calls no function that leads back to the one that is changed.
- The right side costs no more there, with the constants and the ranges that are known at
  that place. For `over(a = a, b = 1u32 << n)` a product can be better than a division, and
  for an `n` of 3 the left side is one shift. Then the call stays as it is, and nothing is
  said. Of two that take the same time the one with fewer bytes is taken, and else the right.
  A side with a loop for whose turns no limit is known costs more than one with a limit for
  each loop, and where both have such loops each of these counts as 100 turns. Where nothing
  says what a side costs the call stays as well.

A line that could never be used is refused with the reason (`X011`), so that nobody waits
for it: also one that holds and whose limits no use can show. Shaders are not changed, and neither is a function that holds a [secret](secrets.md).

A program uses the lines of every module that it has, also of one that it only names. Such a line is
decided there too, and nothing is told of it: that is for whoever checks its module.

What only comes close is no identity. Two rotations that cancel each other leave
the last bits of a rounding, and a `property` says how far off they may be. Text
that is written again in one of several ways is a `property` too.

#### Rules of the operators

A line of `rules` says what an expression with the operators can become. The compiler puts the
right side in the place of the left one wherever it finds that, in all code, and tries the lines
from the first on. Only the module [OperatorRules](../src/std/maths/operatorrules.puck) of the
library can declare them (`X012`).

```puck
/// What multiplies and divides by a power of two.
export rules shifts(x, a: const) {
  x * a => x << log(a) when power(a)
  x / a => x >> log(a) when power(a) and unsigned(x)
}
```

A rule is no `identity`. That speaks of one function, whose parameters have types, so the checker
writes its two sides as code and tries them. A rule stands behind no function and holds for every
type that fits, which no numbers of one type can show. It can also ask what no code can: whether
something else uses a part of the expression, or what is known of a value.

- The names stand in brackets behind the name of the block, without a type. One with `: const` is
  a constant. There is room for 11 constants and 15 values in a block, whose lines can share them. The left side has
  each name that the rest of the line uses.
- What is made of constants alone is worked out exactly. A rule whose result does not fit its type
  does not hold there.
- What an operator joins on the left side is of one type. The right side joins only what is of one
  type by that, or by what `when` asks: `bits(x) == bits(y) and unsigned(x) and unsigned(y)`. Both
  sides are of the same type.
- A new `+`, `-`, `*` or `<<` claims that its result fits if all that the rule takes the place of
  did. Otherwise, and inside `wrap`, its low bits are the result.
- An outermost operation that stops at the ends of its type is taken only where the right side is no new one and all
  below it claims to fit: `sat(wrap(x + y) - x)` is not always `y`.
- A comparison `x < b` with a constant stands there as `x <= b - 1`, so a rule asks for `<=` and `>=`.
- A side has at most 64 names, numbers and operations, and a left side at most 6 operators whose
  operands can trade places, such as `+`. There is no other limit: a rule reads as deep as its left
  side goes.
- A rule is for single values. Vectors stay as they are.

Beside the operators and `if`, a line can have `min`, `max`, `clamp`, `abs`, `rotl`, `rotr`,
conversions such as `i64(x)`, on its left side `raw`, and these words:

| Word | Stands | Gives |
|---|---|---|
| `wrap(e)` | right | the low bits of what is worked out in it |
| `word(x)` | right, `when` | the bits of `x` as a `u32`, or as a `u64` if it has more than 32 |
| `low(x)`, `high(x)` | right, `when` | between which numbers `x` lies |
| `bits(x)`, `top(x)` | right, `when` | the bits of the type of `x`, and the greatest number of one of up to 64 bits |
| `one(x)` | right, `when` | what multiplies `x` without a change |
| `log(a)`, `fill(a)`, `inverse(a)` | right, `when` | the place of the highest bit, a one bit in each place up to that, and what an odd number gives 1 with in 64 bits |
| `odd(a)`, `power(a)` | `when` | whether a constant is odd, or a power of two |
| `nonzero(x)`, `unsigned(x)` | `when` | whether `x` is known not to be zero, and whether its type has no sign |
| `exact(x)`, `any(x)` | `when` | true: the rule holds for fixed-point numbers too, or for every type. Without either, all values are whole numbers or truth values |
| `once` | `when` | whether nothing else uses a result inside the left side |
| `fits` | `when` | whether all operations of the left side claim that their results fit |

##### Every type that it allows

A rule means every type that its left side and `when` leave. It is right if it holds for all of
these, and one that holds for some only has to ask for them. `puckc check` of the module asks the
prover about each (`X012`): it names the types that the rule is proved for, those
that it is wrong for, with numbers that show it, and those without a proof, which says nothing of
whether the rule holds there. Where a condition would leave just the proved ones it says which.

##### Each rule goes down

Rules feed one another: `x % a` becomes `x - x / a * a`, and `x / a` in that a shift. So the right
side of each has to be lower than the left one in an order that is the
same for all (`X012`). Then any rules together come to an end, in whatever order they are used, and
nobody has to know those of another module. From the heaviest to the lightest there are:

`%` · `/` · `*` · `clamp` · `min` `max` · `if` · `and` `or` · `==` `!=` `<` `<=` `>` `>=` · `not` ·
`abs` · `+` `-` · `-x` · `>>` · `<<` · `rotr` · `rotl` · `&` `|` `^` · `~` · conversions · names · constants

One side is lower than another

- if it is a part of that: `x & a => x`,
- if its operator is lighter, and each of its operands is lower than all of the other side:
  `x % a => x - x / a * a`, however many operators that takes,
- or if both have operators of one weight and its operands are lower, in whatever order they stand:
  `x + a + b => x + (a + b)`. So `x | y => y | x` is no rule.

What is made of constants alone counts as one constant, and all constants are of one height. Only
where nothing but constants differs they are compared. One is lower if it is nearer to zero, or as near
and without a sign, and `when` has to say so: `x % a => x % -a when a < 0`, or `b >= 0 and b < a` for
`b` in the place of `a`. Of truth values `&`, `|` and `^` are as heavy as `and`. A rule for any type has to
go down for those too.

As a guard the pass uses at most 100 rules one after another from one operation on.
Where another one could be used, no code is made (`RUL01`): what it is would hang on that number.
The refusal names the function, the place, the expression that it began with, and the last rules.

What the order refuses can often be said the other way round. A form that only a processor likes
is no rule: [Isel](../src/compiler/native/isel.puck) makes instructions of what the rules leave.

A block is a constant `[u8]` with one line of text for each rule, which the compiler reads when it
starts. The compiler has the rules that it was made with, and not those of the program that it compiles.

### What a function usually gets

A `workload` block describes representative inputs
for a [cost estimate](budget.md#2-the-plans-budget-section). It draws
integers, fixed-point numbers, booleans and their vectors uniformly within
their declared ranges.

```puck
workload(x: u64 in 0..1048576) { align_down(x = x, to = 64) }
workload(axis: fixed64x3 in -1..=1, turns: unit64 in -1..=1) {
  let q = about(axis = axis, turns = turns) else { return }
  inverse(q = q)
}
```

End with a call to that function, optionally in a typed `let` to choose
an overload. The estimate covers this call, including a `none` result, and no
earlier one: the lines in front of it can call the same function to set up what
it is asked about. Literals can fold into the code. Drawn parameters cannot. A
false condition or early return discards a draw. Multiple blocks on one function
need distinct names.

## Diagnostics

- `puckc check --fix` applies only [edits marked `fix`](words.md#messages); `--json` outputs JSON Lines (one per remaining diagnostic after `--fix`).
- `also` groups uses of a missing name. Dependent diagnostics are suppressed until earlier errors are fixed.
- `E004`: a cycle of calls has no limit, or a call does not make its formula smaller. `E017`: a limit of a cycle is
  missing, wrong or says nothing. `E021`: a call keeps its caller on a circle that states no depth. See
  [functions that call themselves](#functions-that-call-themselves).
- `puckc explain` lists the codes, each with its rule in a sentence. In a checkout, give a code or
  `code.case` to see a [rejected program and its correction](../cases/README.md#explanations).
- `// says` marks a [diagnostic case](../cases/README.md). `--fix` leaves it untouched.
