# Language reference

[Make a world](author.md) · [Numeric results](arithmetic.md) · [Effects](pir.md#4-effects-and-the-verifier)

## 1. Source and drawing

Names match `[A-Za-z_][A-Za-z_0-9]*` and distinguish case. Built-ins need
no import. Whitespace separates tokens. A newline before `(` or `[` starts
a new value. `//` ends at newline. Hex integers start with `0x`.

Source and text are UTF-8. Escape direction marks. A string gives a byte
view `[u8]`, or a zero-terminated address when a raw module expects `ptr`.

- Single-line escapes are `\n`, `\r`, `\t`, `\0`, `\"`, `\\` and Unicode
  scalars such as `\u{1F41F}`.
- A line ending in `"""` opens literal text. The closing `"""` starts a
  line after zero or more spaces. Strip that many spaces from each
  intervening line and join with LF. Empty lines may stand bare.

A single-quoted character is a bare integer: `'0'` is 48, and `c - '0'`
is a digit’s value. Write one printable ASCII character or an ASCII escape
(`\n`, `\r`, `\t`, `\0`, `\'`, `\\` or `\u{0}` through `\u{7F}`). Other
characters take several UTF-8 bytes and are refused. To specify a width,
convert: `u8('0')`.

### Passes

A compute pass produces one value per element for the rest of this frame.

```puck
pass scaled: compute(777) {
  kernel(i: element_index) -> u32 { u32(i) * 2 }
}
```

The count is a constant from 1 through 4,194,240. The index is an `i32`
in `0..777` here. Return a 32-bit or 64-bit number or vector. A later
kernel, vertex or fragment in this module can read `scaled[n]` if it can
prove that `n` is in range. Each module instance has its own results.
Only the kernel writes them. They never enter simulation state.

A shader can pass `scaled[n]` to a function with `where T in any`.
A vector fills `T` as one value. A block passed to the function can read
`shown` and earlier results. A call that returns nothing can end a loop
body or an arm of an `if`. The stage still has to give its output.

Only a module’s first graphics pass may set `clear`. Draw opaque passes
first, then blended passes far to near. `blend = over` expects premultiplied
colour. `blend = add` sums colours. See [drawing and blending](frame.md#3-what-a-shader-reads).

- A vertex takes `i: vertex_index` and optionally `n: instance_index`.
  Return `position` or a tuple such as `(position, ink: float32x3, cell: u32)`.
  Fragment inputs match extra outputs by name, order and type.
  Floating-point values interpolate in perspective. Integers come from the first vertex.
- A fragment returns `color0`, skips a pixel with `discard` or, with `depth`,
  returns `(color0, position)` to move depth farther away. Both stages
  see `screen_size` in pixels as `float32x2`.

`shown` reads snapshots of local state or an [owner’s exported state](#8-worlds).
It accepts members and proved indices. For `let w = shown(walls[n])`,
each struct member is read where used. Fixed-point lanes become `float32`,
booleans stay boolean, and integers and flag sets through 32 bits become
`i32` or `u32` by signedness. Constants and table elements follow the same
rules but need no `shown` for shader types. Shader tables hold at most 256 elements.

`latest(field)` takes the current snapshot without interpolation. The snapshot
does not change while a shader runs, so two reads of a number are equal in a
proof, and what a struct says of its members in a `where` holds. It keeps
`fixed64`, `unit64`, `i64` and `u64` lanes in their stored type. For example,
`float32(latest(radius) * latest(zoom))` rounds and saturates the product
before conversion. These operations need a card with `shaderInt64`.

You can compare two sampled structs or pass one to a function if every
member keeps its stored type. For a struct of `u32x3` and `fixed64`, use
`latest(lights[i])` to pass both together. To interpolate the fixed-point
member, read it separately with `shown`.

`shown(pos - eye)` subtracts matching `fixed64` scalars or vectors before
conversion. Compare occupant IDs with `shown_before` and `shown_now` to
avoid interpolating across slot reuse. An enum or optional value and its
payload come from one tick (latest by default). Payloads bound by `match`
or `if let` follow the same conversions.

## 2. Migration

`puckc check` accepts a draft. Compose into the previous output directory
to check `old` against the previous plan and layout. Rename a field with
`level: fixed64 = 0 from height` or drop it with `retired total`.
See [what happens to earlier names](layout.md#5-field-identity-and-lineage).

Changing units alone leaves the layout unchanged. To convert whole litres
to millilitres, change the field and put `migrate` beside `state`.

```puck
state {
  millilitres: u64 = 0
  retired litres
}
migrate { millilitres = u64(old.litres) * 1000 }
```

Read previous state through `old`, using old variant names. Assign each
field without arrays at most once. Write array elements in place.
Unassigned fields keep [derived values or defaults](layout.md#7-zeroing-and-what-migrations-derive)
even on early return. Removing [`migrate`](plan.md#6-migration-programs)
too soon lets older saves take those values silently.

## 3. Seats

All inputs bound to `seat pad` share one record type, a state struct
without arrays that admits all zeros at rest, or an array of optional
records for several players. See [device mappings](input.md#7-device-events).

## 4. Values and control

### Types and literals

Types include `bool`, [integers](arithmetic.md#3-integers),
[fixed-point numbers](arithmetic.md#2-fixed-point), structs, enums and
flag sets. Floating-point code adds `float32`. Append `x2`, `x3` or `x4`
for vectors. Parentheses group expressions or form vectors. Brackets
form arrays, including `[x]` for one element.

- A suffix (`0.1fixed64`) preserves the exact literal. A conversion
  (`fixed64(0.1)`) rounds. Otherwise the other operand or destination
  supplies the type through `+ - *`, `min`, `max`, `clamp`, `if` branches
  and vector lanes. Compared with a stored fixed-point value, a constant is
  [the number that storing it gives](arithmetic.md#fixed-formulas), and
  compared with a formula it is exact. Without context, integers default to `i32`.
  Decimals and vectors require a type, but shader code takes a decimal
  as `float32`.
- Evaluate bare integer expressions before checking that the result
  fits the type. Width-dependent `~`, `wrap` and `sat` require a typed
  operand, as in `wrap(5u8 - 6)`.
- In a [fixed-point formula](arithmetic.md#fixed-formulas), a decimal
  beside an integer defaults to `fixed64`. In a product expected to give
  `fixed64`, a literal or integer paired with `unit64` takes `fixed64`.
- An integer converts implicitly to a fixed-point destination if its
  inferred range fits, and to `float32` if it is within ±2²⁴, where
  `float32` holds every integer: with `n` in `0..96`, a shader writes
  `n * 0.15`. A wider one could round and says `float32(...)`. An integer
  quotient also requires explicit conversion. In a fixed-point or floating-point context, bare integer
  division must have no remainder. `8 / 2` gives 4. Use `7.0 / 2` for 3.5.

An untyped `const` stands for its parenthesized expression, typed at each
use. `const third = 1.0 / 3` stays exact. The expression is a bare number
or boolean built from literals, `bits(T)`, other untyped constants,
`+ - * / % << >> & | ^`, `min`, `max`, `abs` and `clamp`. A constant without a type
whose formula names typed constants of one type, and no bare number alone, has that type:
with `const page: u64 = 4096`, `const in_page = page - 1` is a `u64`.

### Ranges

A declared range gives constant limits for an integer or fixed-point
state field, member, array element, parameter, result or local.
`speed: fixed64x3 in -300..=300` limits each lane. In types, loops and
slices, `a..b` excludes `b` and `a..=b` includes it. Type ranges must be
nonempty. Omitted ends use lane limits.

An integer result’s upper bound may be a parameter of the same type,
as in `fn floor_modulo(a: T, b: T in 1..) -> T in 0..b`. For `u64` it may
also be a view’s length. A present `u64 in 0..length(items)?` indexes the
caller’s view.

- The checker proves that writes, arguments and returns fit after
  [rounding](arithmetic.md#1-notation) unless the code handles [failure](#failure).
- Read-only views accept narrower element ranges. Writable views and
  references require identical ranges. Atomics, `load` and `store` use
  unrestricted words. Raw and foreign code must preserve declared ranges.
- Fixed-point `sqrt` needs a nonnegative input. Divisors must be nonzero,
  shifts valid and [integer results](arithmetic.md#3-integers) in range.
  See [`wrap` and `sat`](#operators-and-loops) for integer overflow modes.
  Only `unit64` allows wrapping fixed-point sums and differences.

#### How the checker infers ranges

With `state { lit: u32 in 0..=24 }`, the checker refuses `lit = lit - 1`
in the tick. The difference ranges over `-1..=23`. Guard the subtraction.

```puck
tick { if lit >= 1 { lit = lit - 1 } }
```

`lit = sat(lit - 1)` also passes. Stopping silently at zero can hide a wrong count.

In a function taking `own: &State`, `for i in 0..24 { own.lit += 1 }`
fails even after `own.lit = 0`. The loop tracks a local name or a tick’s
own field. To recount through a reference, write once at the end.

```puck
fn recount(own: &State) {
  var found: u32 in 0..=24 = 0
  for i in 0..24 { found += 1 }
  own.lit = found
}
```

A range has two inclusive
ends and may exclude zero. A vector shares one range across lanes.
[Fixed-point formulas](arithmetic.md#fixed-formulas) stay exact until
a rounding point, which rounds both ends.

| Code | Its range |
|---|---|
| number | itself |
| name | last assigned range or declared range |
| state field, member, element, result of a call | declared range or type range. A parameter bound follows the argument’s range |
| `a + b`, `a - b`, `a * b`, `a << n`, `a >> n`, `a / b` | minimum to maximum over the four pairs of ends |
| `a / b` when `b` spans but excludes zero | integer magnitude at most that of `a`, nonnegative for nonnegative operands. Fixed point takes the type range |
| `a % b` | zero or the sign of `a`, magnitude at most that of `a` and below the largest magnitude of `b` |
| `a & b` | zero to the upper end of a nonnegative operand, the smaller upper end if both qualify |
| `a \| b`, `a ^ b`, neither negative | from zero to the least 2ⁿ − 1 that is no less than either |
| `min`, `max`, `clamp(x, a, b)` | end by end for two or more, `clamp` as `min(max(x, a), b)` |
| `abs(a)` | how far `a` may lie from zero |
| `if c then a else b` | outer ends of the branch ranges, each under its own condition |
| conversion, `floor`, `round`, `raw` | what the two ends become |
| `wrap`, `sat` | unchanged if it fits. Otherwise `wrap` gives the type range and `sat` clamps both ends |
| `x * x` | also never below zero, for a name `x`, or in a fixed-point formula for any `x` of names, numbers, `+ - *`, `abs`, `min`, `max` and `clamp` |
| `a + (b - a) * t`, fixed-point, with `a` a name and `t` in `0..=1` | outer ends of the ranges of `a` and `b` |

Other expressions take their type’s range.

**Conditions.** A condition holds in its branch, in its `while` body and
after an `if` whose other branch leaves. Where paths meet, only common
facts survive. An empty range makes a path unreachable and proves everything there.

- `a < b` puts a name `a` below the upper end of `b` and a name `b` above
  the lower end of `a`. Other comparisons work likewise. `==` intersects
  ranges. `!=` trims one value from an end or excludes zero.
  A true `and` establishes both operands, a false `or` both negations.
  `not` reverses the condition. A true `all` and a false `any` bound the
  whole vector and tell of each lane what its own comparison would.
- For unsigned names, `b <= a` proves `a - b >= 0` and `b < a` proves
  `a - b >= 1`. See also [relations between names](#proofs-and-lifetimes).
- Comparing `a - b` or `abs(a - b)` for two names bounds both `a - b`
  and `b - a`. The bound holds for vectors once proved for each lane.

- A comparison of a sum of names, each times a constant, holds for the same
  sum in the same order wherever it stands, with any constant added.
  `y * 16 + x + 1 < 256` proves `v[y * 16 + x + 1]`, until a name changes.
- For `n` never negative and a constant `k`, a comparison of `n % k` also
  bounds `n`: with `i in 0..256`, `i % 16 < 15` gives `i <= 254`.
- What is learned of a `let` that cannot change is learned of the names it
  was made from, if they cannot change either, and of a number that it
  copies until that number is written: after `let n = own.pending`, the
  condition `n < 9` also bounds `own.pending`.

**Writes.** Assignment cancels prior facts about a name. Repeated reads
of a number in memory written the same way (`own.coins`, `v[i]`,
`v[y * 16 + x]`) count
as one name until a store to that place or through another reference or
view, a call with a writable argument, or a change to `i`. Writing another
member preserves the facts, and so does writing an element that cannot be
the same one: `own.tiles[i] = 1` leaves `own.coins` alone, and `w[i + 16] = x`
leaves `w[i]`. Raw modules know nothing about repeated reads
because other threads may write.

**Loops.** In `for i in a..b`, `i` is at least the lower end of `a`
and below the upper end of `b`. On entry a loop cancels prior facts about
each name it assigns, unless the name only counts.

- An integer or fixed-point name `n` only counts when each assignment is
  `n = n + e`, `n = e + n` or `n = n - e`. Here `e` cannot name `n`, and
  nothing else may change `n`. A call with `&state` may change every state field.
  A member of a struct held by value counts as such a name, `sum.n += 1`.
- For at most `N` iterations adding at most `s` each, `n` can gain at
  most `(N - 1) * s` at body entry and `N * s` at a `while` test or after
  the loop. The same holds for decreases. Nested limits multiply.
- An integer gaining at most one per `for` iteration also keeps its upper
  bound relative to the counter. Starting at zero, `n` can index `to[n]`
  wherever `to[i]` is proved until `n` changes, and `to[0..n]` fits after the loop.

**Polynomials.** For a fixed-point formula with a repeated name, the checker
intersects the range above with the interval from the least to the greatest
Bernstein coefficient over the names’ ranges.

- Sums, differences, negations, products and division by constants expand.
  Each other part counts as one name with its own range. Identical parts
  share a name unless they contain an `if` or a call. A vector counts as
  one name. A `let` rounds and gives its value a new, independent name.
- A `min` or `max` with a number, where the ranges keep its other side
  from crossing the number, is the other side. It still counts as one
  name too: among the first four `min`s and `max`s with a number, every
  choice of expanding or naming those that the ranges fold is bounded, and
  the checker intersects the intervals. Narrower ranges fold more, so they
  never widen a bound.
- The degree in each name is at most 15. Multiplying `degree + 1` across
  names must give at most 1,024. Beyond either limit the ordinary bounds
  apply, with eligible parts still bounded as polynomials.

The compiler may prove more than this to accept more programs or make them
faster. A refusal must follow from the rules above or a missing proof, never
from an extra fact.

### Bindings and calls

Module declarations are visible throughout their module. Names are distinct,
but a local value or parameter may have a function’s name: before `(` a name
is a function, anywhere else a value, as in `let slope = slope(a = x)`.
Only a parameter of type `fn(...)` is called itself.
A function cannot read state fields or inputs by name and may reuse their names locally.
Ticks, migrations and passes reserve them.

- `let` binds once. `var` allows reassignment. Supply a type or initial value.
  Every path must assign before reading. `let (s, c) = pair` evaluates once
  and binds lanes or members in order. Use `_` to skip one.
  Discard an unwanted result with `let _ = f()`, also one that may be missing.
- An untyped `let` without `else` of `+`, `-`, `*` and unary `-` over names,
  their lanes, members and elements, and literals, all of one integer type T, whose value may leave T, stands
  for its expression. It works out the value once, where it is made, and each
  read gives what the expression gives written there: exact where exact
  width holds, `wrap` included, and otherwise required
  to fit T. Its type is T. With an `else`, such a `let` says its type.
  T is not what a comparison sees: for `n: u32 in 0..=9`, `let d = n - 9`
  has type `u32`, and `d < 0` still compares the exact value, down to −9.
- `x += e` assigns `x + (e)`. Like `-=`, `*=` and `/=`, it evaluates the
  place once, reads its old value, then evaluates `e`. None yields a value.
- Name struct members and call arguments in declaration order. `positional fn`
  and variadic foreign functions take unnamed arguments. Built-ins are
  positional except `atomic_compare_exchange`, `add_carry`, `sub_borrow`, `cpuid` and SHA steps.
  A type argument always comes first and takes no name.
- The members of a `positional struct` are given by their order and without names (`T033`), and those with a default at
  the end can be left out. Where the place says the struct, two values or more in parentheses are one, as the rows of a
  table are. One value without a name reads a struct at that address, `Spelling(p)`, so a `positional struct` needs a
  second value beside a lone member or a first `ptr` (`T010`).

  ```puck
  positional struct Spelling { text: [u8] op: Op form: Form gives: Gives = .both }
  const spellings: [Spelling] = [
    ("add", .add, .two),
    ("shl", .shl, .shift, .carry),
    Spelling("not", .not, .one, .nothing)
  ]
  ```
- `x.f(...)` is a call of `f` with `x` as its first argument, where `x` has a struct or an enum as its type:
  `orders.push(order)` is `Queues.push(to = &orders, it = order)`, the same call with the same code, facts and price.
  - `f` is a function of the module that declares the type of `x`, and its first parameter takes `x`. In that module it
    need not be exported. No other module is searched, and none needs an `import` for it.
  - Where that parameter is a `&T`, `x` is a place that can be changed (`N011`, `T026`). In a tick, `state.f(...)` hands
    over `&state`.
  - The other arguments are named as in every call. One alone needs no name, also a block:
    `hold.each((it) { ... })`.
  - Calls follow each other, as in `boat.side.other().other()`, also through types left open.
  - A struct with a member and a function of one name is not called so (`N008`): write `Module.f(...)`.
  - A module before the dot keeps its meaning, and so do the words of [populations](#populations), scripts, inputs and `host`.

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
- Functions use `return`. A call may end a statement block. Shader stages
  end with their value.
- A function may call itself if it [states how deep](#functions-that-call-themselves).

### Facts

A `where` after a function's header says how its parameters and its `result`
stand beside each other.

```puck
fn left(bag: u32, taken: u32) -> u32 where taken <= bag { return bag - taken }
fn part(v: [u8], start: u64, count: u64) -> [u8] where start + count <= length(v) {
  return v[start..start + count]
}
fn half(n: u32 in 1..) -> u32 where result < n { return n / 2 }
```

- Each call has to prove what is said of the parameters, from ranges and from
  what was asked before (`R020`), or it takes its `else`. In the body it is known,
  as behind an `if`. Shaders can prove a fact, and have no such `else`.
- What is said of `result` is proved at each `return` and known after the call.
  For `T?` it speaks of the value that is there. `-> u32 in 0..n` is the short
  way to say `result < n`.
- A fact compares sums and differences of whole or fixed-point numbers up to
  64 bits, times constants, and the lengths of views, with `<`, `<=`, `==`,
  `>=` or `>`. Join several with `and`. `all(least <= greatest)` says it of each
  lane of two vectors (`T047`).
- Comparisons that no arguments can meet together are refused where they stand,
  as `where x < y and y < x` is, with each comparison that takes part (`T047`).
  The checker finds those that leave a parameter no number in its range, and
  those of which one is the opposite of what the others prove.
- A struct says facts of its own members in a `where` after its `}`, as in
  `struct Span { low: i32 = 0 high: i32 = 0 } where low <= high`. They hold in
  every value of it: proved where one is made and at each write to a member
  that they name, or to one lane of it, known wherever such a member is read
  (`R021`). The start values have to satisfy them, also in `stack`, where a
  member without one begins with zero. To change two members, write the struct
  whole as `s = Span(low = a, high = b)`.
- A seat, port, question or answer can carry a struct with facts. The receiver
  checks its facts and ranges on arrival and rejects invalid values before
  the `tick` runs.
- In `state` an edit can make a struct say more than it did. `puckc run` then
  gives each one that breaks it its start values back, for all members that its
  facts name, and says how many. A plan for players is refused until a
  `migrate` block makes them (`LAY08`).
- Facts belong to the signature: other modules see them. A function that is
  called from outside, by a question or by foreign code, cannot have them.
- `where T in ...` limits a type and comes first, in a `where` of its own.

A module says what always holds between the fields of its state after the `}` of its `state`:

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

- It names fields that are whole or fixed-point numbers, as a fact of a struct names its members. The start values
  satisfy it (`R021`).
- It is known where `begin`, `tick` and a function that takes `&State` begin, and after a call that was handed the state.
  It is proved where they and `migrate` end, at each `return`, and before the state is handed to a function (`R021`).
  Between those places the fields are written one after the other, as in `lock`.
- A write of a whole-number field as itself plus or minus other names, such as `own.vault = own.vault - pay`, moves
  what is known of a sum along: the two writes of `lock` give the sum back. The formula has to be exact, so `sat` and
  `wrap` end it, and so does a fixed-point field.
- After an `if` it holds if it held where both sides end. A loop that writes one of the fields loses it: the check
  cannot yet say that it holds at each turn.
- A script cannot write a field that it names; it calls a function that takes `&State`. A test that sets such a field
  of a `stack(State)` restores what the state says before it calls a function with it.
- A `raw` module's state says nothing of its fields (`T047`), since other code may write its memory.

### Functions that call themselves

A function that calls itself, directly or through others, says in its header how deep the calls go. So the stack of a tick is
known, and so is its end.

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

- `depth N` is the most calls of the function that are open at once, the first one included, from 1 to 65,536.
  `bound N` after it is the most calls in all until the first one returns. Each counts for one call from outside.
- A depth can be a formula: a sum of parameters and numbers, or of lengths of views, that is at least 1. Each recursive call is
  then proved to make it smaller, as is `left - 1 + 1 < left + 1` above (`E004`). Nothing is counted, and no call can fail.
- `bound` can be left out where the depth allows at most 2³² − 1 calls (`E017`): `best` makes at most 7,381. With `bound` alone,
  the depth is the same number.
- A recursive call past a limit takes its `else`. Without one it is a fault that names the functions:
  `` Trees: total -> total: more than 64 calls deep (`depth 64`) ``.
- Functions that call each other lie on one cycle. Each way around it passes a function with a depth. Those that state numbers
  count together and state the same ones. Those with a formula prove that the next one's is smaller.
- Every recursive call takes a level, also one that is the last thing a function does. The compiler may make a jump of such a call
  where that saves time, which nothing in the program can tell. For a loop, write a loop.
- References, views, `&State` and an open type go on as in any call. A block can be handed on, but a recursive call cannot get a
  new one, and no block can hold a recursive call. Scripts cannot call themselves.
- Shaders refuse such a function (`E003`): SPIR-V, the language of Vulkan shaders, allows no function to call itself.

### Functions for several types

A `where` clause selects the group of types to check at the definition.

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
| `integer` | both groups above |
| `fractional` | `fixed64`, `unit64`, `float32` |
| `number` | `integer` and `fractional` |
| `where T in u32, u64` | the types listed |
| `any` | [every type of value](#a-type-left-open), with rules of its own |
| `zeroed` | those of `any` of which all-zero bytes are a value, for [room from a source](#room-from-a-source) |

`fractional` and `number` exclude `float32` if a `T` parameter has a declared range.
A group leaves out `u256` and `i256` for a function that has vectors of `T`, since there are none of these two.
The types of the arguments select a version, then the expected result, then
bare numbers, as in `ceil_divide(a = 10u32, b = 4)`. A range never does:
arguments that say different types for `T` are refused (`T001`), and one that
is made of two integer types says none.
A bare decimal then rules out the integers.
Ticks, migrations, examples and constants rule out `float32`. A shader
can also use fixed-point types when the arguments select one.
Between `fixed64` and `unit64`, bare numbers alone take `fixed64`.
In a plain function a call with only bare numbers needs an expected type, as in
`if within(a = (1, 2), b = (4, 6), r = 5)`, and takes `fixed64` there too.
`property` runs for each type except `float32`.

- `bits(T)` gives the width as a bare integer, including in ranges.
- `greatest(T)` and `least(T)` give the ends of an integer or fixed-point type. The end of an integer type reads
  like the number written out: it takes the type of what stands beside it, and alone the type `T`. That is also the
  width for `~`, `wrap` and `sat`: `~greatest(u8)` and `wrap(greatest(u8) + 1)` are 0.
- `unsigned(T)` and `signed(T)` keep the width. `wide(T)` doubles it.
  `unit(T)` maps both fixed-point types in `fractional` to `unit64` and
  preserves `float32`.
- Use these types like `T` for conversions and vectors, as in
  `wide(T)(a)` and `unit(T)x2`.

**Lanes.** `N in 1..=4` covers numbers and vectors. At `N = 1`, `TxN`,
`fixed64xN` and `unit(T)xN` mean `T`, `fixed64` and `unit(T)` everywhere,
including conversions. For `i32` the four widths are `i32`, `i32x2`, `i32x3` and `i32x4`.

```puck
fn mix(a: TxN, b: TxN, t: T) -> TxN where T in fractional, N in 1..=4 {
  let f = clamp(t, 0, 1)
  return a * (1 - f) + b * f
}
```

- The arguments and the expected result give `N`. Bare numbers show
  theirs, so `(1, 2, 3)` has three lanes. The arguments must agree.
- In the body `N` is a bare integer.
- A struct may have lanes and nothing else open, as in
  `struct Box { least: fixed64xN greatest: fixed64xN } where N in 2..=3`.
  Each lane count defines a distinct struct, written `Box(3)`, or `Box(N)`
  in a function over `N`. `Box(least = ...)` takes its lanes from its
  members or from the expected type.
- A shader overload may have lanes of its own, as in
  `fn unit(v: float32xN) -> float32xN? where N in 2..=4`. The function
  before it then lists its fixed-point types.

Only modules whose [bodies travel](plan.md#1-products-and-their-keys)
can export such functions. Callers copy the selected version.

### Behaviour handed to a function

A parameter of type `fn(...)` stands for what the function is to do.

```puck
fn each(count: u32 in 0..=9, do: fn(i: u32 in 0..9)) { for i in 0..count { do(i = i) } }

fn total(count: u32 in 0..=9) -> u32 {
  var sum: u32 = 0
  each(count = count, do = (i) { sum = wrap(sum + i) })
  return sum
}
```

- Give it a block with a name for each of its parameters, `_` for one that
  is not needed. Or name a function, as in `before = Cards.lower`, or
  a parameter of the same kind, which hands it on. The function must accept
  the full parameter ranges and return a value within the result range.
  If it requires a fact about its arguments, call it inside a block that
  proves the fact (`T046`).
- The block reads and writes what is in scope where it stands. It runs
  whenever the function calls it, never or many times, so afterwards the
  checker knows of a variable that it writes only the declared range.
  When a call takes several blocks, each must work even if the others ran first.
  To count, check first: `if n < most { n += 1 }`.
- Its last expression is its result, in each arm of a last `if` too.
  `return`, `break` and `continue` cannot leave it (`T044`). A function
  that can stop early takes a behaviour that gives a `bool`.
- A call whose block writes a variable around it stands alone, like one
  with `&state` (`T036`). The two cannot meet in one call.
- Behaviour exists while compiling only. It is called or handed on, and never
  stored or returned (`T045`). A block can read a [struct containing arrays](#6-arrays-and-references)
  in place. For a view, pass an index and read the element in the block.
- Each call makes its own copy of the function with the behaviour in it, also
  in shaders and of functions from other modules whose
  [bodies travel](plan.md#1-products-and-their-keys). A `raw` module cannot export one.
- `property` and `example` call such a function with a block, like other code.
  Its time is that of its `workload` block, since it has none without one.

### A type left open

`where T in any` says that a function or a struct does not care what `T` is.

```puck
export fn find_index(items: [T], predicate: fn(it: T) -> bool) -> u32? where T in any {
  for i in 0..length(items) { if predicate(it = items[i]) { return i } }
  return none
}

let slot = Lists.find_index(items = units, predicate = (it) { it.owner == 0 }) else { return }
```

- The body can move a `T`, keep it, return it, hand it on and compare it with
  `==` and `!=`, and take its [`hash`](#built-ins). It knows no member, no order and no size (`T049`): take a
  rule as a [behaviour](#behaviour-handed-to-a-function), and room as `room: &[T]`.
- `T` stands for numbers, vectors, `bool`, enums, names of members and structs
  of these. A struct that holds an array stays in its place (`T011`): pass a
  view of indices, and read the elements in the block.
- A call finds `T` from its arguments. What a view, a reference or a struct
  holds decides, then the values, which must agree, then the expected result.
  A bare number says nothing (`T041`).
- `where T in zeroed` stands for fewer types: those of which all-zero bytes are a value. The function can then make
  [room](#room-from-a-source) of `T`, which it cannot with `any` (`T049`), and a call refuses every other type
  (`T011`), such as `u32 in 1..`. A function with `any` cannot hand its `T` on to one with `zeroed` (`T011`).
- Only a result can be `T?` in such a function. In a struct a member can be one,
  but a function that leaves `T` open cannot read it.
- The function is checked once, where it stands, so its callers never see a
  mistake inside it. A `property` draws `u32` for `T`, since code that only moves and
  compares values treats all types alike.
- `where K in any, V in any` leaves two types open, or more. A call finds each
  on its own. No clause of another kind stands beside them but [facts](#facts).
- Types that lie in memory alike share one copy of the code. It is the code
  of the function written out for that type, in shaders too.

A struct can leave a type open too, and is then a struct for each type:

```puck
export struct Queue { items: [T; 32] first: u32 in 0..32 = 0 count: u32 in 0..=32 = 0 } where T in any
export fn push(to: &Queue(T), it: T) -> bool where T in any { ... }

state { orders: Queues.Queue(Order) }
```

`Queue(Order)`, or `Table(Item, u32)` for two types, is as any other struct in state, saves, edits and exports. Written as
`Queue(count = 1, ...)` it takes its type from the place it goes into, or
from its members. A `raw` module cannot export functions that leave a type open.

### A match as a value

A `match` stands where a value does, outside a constant and a shader (`E002`): its value is the last expression of the
arm that runs, which each arm ends with (`T022`), or the arm leaves with `return`, `break` or `continue`. Nothing after
the match runs then, so an arm may leave only where the match is the whole value of its statement.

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

`count`, `sum`, `any`, `all`, `min` and `max` take a loop and give one answer: what the loop goes over, a `where` that
picks the steps, and a block whose one value is that of each step.

```puck
let moored = count(for b in boats where b.moored)
let tonnage = sum(for b in boats where b.moored { b.cargo })
let alert = any(for b in boats where b.distress)
let open = all(for d in depths { d >= 4 })
let deepest = max(for (id, b) in boats where not b.moored { b.draft }) else 0
```

- The loop goes over a range, the elements of an array or a view, or the members of a population, as `for` does.
  Without a block, the value of a step is what it goes over: `sum(for i in 0..8)` is 28.
- `count` gives a `u32` up to the most steps, and takes no block (`T018`). `any` is `false` and `all` is `true` where no
  step is picked; `all` needs a block. `sum` takes numbers whose sum over the most steps fits their type (`R001`
  otherwise: give the block a wider type). `min` and `max` give `T?`, `none` where no step is picked.
- What the `where` says holds in the block, as `where d > 0 { 100 / d }` needs.
- A query runs where a loop does, in a function or a tick, and not in a constant or a shader (`E002`).

### Operators and loops

Precedence from low to high is `or`, `and`, `not`, comparisons
(`== != < <= > >=`), `|`, `^`, `&`, `<< >>`, `+ -`, `* / %`, unary `- ~`.
Comparisons cannot chain. Parenthesize `and` inside `or` and mixtures of
bitwise operators with arithmetic or one another. `and`, `or` and
`if c then a else b` evaluate only the operands needed.

**Exact width.** Where an integer is compared, is an index or the end of a
slice, stands before an `else` or goes into a place,
`+ - * / % & >>`, unary `-`, `sum`, `min`, `max`, `clamp`, `abs` and `if` are
exact up to 128 bits, in parentheses and inside one another too, on single
numbers and over lanes alike. Into a place of [256 bits](#integers-of-256-bits), or beside a number
that has them, they are exact up to 256. Any other operator needs operands that fit their
types. Shaders have no exact width, but a place in them too takes a single
integer of any integer type that is proved to fit.

A place is a result, an argument, a member, the target of an assignment, a
`let`, `var` or `const`, an element of a constant, a lane of a typed vector,
or an end of a loop whose counter says its type. A single integer of any
integer type goes in if it is proved to fit, so only the result has to: with
`heat: u8`, `heat = max(heat - 180, 0)` stands as written. What is not proved
takes the `else` or is refused (`R001`), and never changes its value. A call's
result has the type that it declares. A `let` or `var` without a type is a
place of the type that its operands have: over two `u32`,
`let apart = abs(a - b)` is a `u32`.

Everywhere else two integers of different types meet in the one whose type
holds every value of the other, operands as well as the arms of an `if` and
what `min`, `max` and `clamp` take: over a `u32` and a `u64`, an untyped `let`
is a `u64`. Where neither does, as with `u32` and `i32`, convert one (`T001`). A
shift's count may be of any integer type, and says nothing of the number that
is shifted: into a `u64`, `1 << n` is a `u64`.

A comparison's operands are exact further: through `+`, `-` and `*` and parentheses, a sum, difference or product
may have up to 512 bits (`R001` past that), and two integers of types that no type holds together compare by value.
So `a * b < c * d` holds for any four integers. The same goes for the value before an `else`, which is compared with
the ends of its place: `let area: u256 = w * h else { ... }`. Such a value stands only there: anywhere else it is refused.

- `sat` holds the result of the one operation directly inside it at the ends
  of its type: `+`, `-`, `*`, `sum`, unary `-`, `abs`, a conversion such as
  `i8(x)`, `round` or `floor`. The operands of that operation must fit.
- `wrap` cuts only its result: what stands in it is worked out exactly, as in
  any place, and the low bits stay, as many as the type of the place has, or
  else the widest integer type in it. With `small: u8`, `wrap(s + small * 100)`
  loses nothing of the product. A second `wrap` or a conversion inside cuts
  where it stands, as in `wrap(wrap(a + b) / 2)`. Shaders, vectors and `unit64`
  cut after each `+`, `-` and `*`.

`for i in a..b` counts upward in the endpoints’ type unless the counter
declares one. Bare integer endpoints give `u32`, or `i32` if either is
negative. `while c bound N` tests before each iteration. Only node code
permits `while c unbounded`.

`for d in depths` goes over the elements of an array, a view or a table of
numbers, first to last. It is `for i in 0..length(depths)` with `d` standing
for `depths[i]`: it is checked as that loop and compiles to the same code.
The element is read and not written, and is a value (`T048`): to change an
element, or to go over structs that hold arrays, count and write `depths[i]`.

`bound N` sets the iteration limit (at most 2³² − 1). A counted loop ends by
itself and needs none, unless its range allows more iterations than that, as
`0..n` does for any `n: u64`. Exceeding the limit faults before a counted loop starts or
when a `while` would continue. An explicit exit like `bound 64 else { return none }`
handles that case. Its `break` or `continue` targets the enclosing loop.

#### Integers of 256 bits

`u256` and `i256` are integers as the others are, with the same operators, built-ins and conversions. An author asks for
them: an expression of smaller types never becomes one by itself. The whole product of two `u128` takes
a place that says so, as in `let n: u256 = a * b`. `mul_wide` gives a `u256` or `i256` for two numbers of 128 bits.

They have no vectors, and are not in shaders. A loop does not count in them, an enum is not
numbered by them, and a fact in a `where` does not speak of them.

### Built-ins

Type names convert values. A vector type given a single number puts it in
every lane, computed once: `fixed64x3(r)` is `(r, r, r)`, and `u32xN(seed)` fills
the lanes of a function over lanes. Function calls never broadcast a scalar to a
vector automatically.
See [arithmetic](arithmetic.md) for numeric operations, including
[`unit_vector`](arithmetic.md#vectors).
Spell the wide operations `mul_wide`, `add_carry` and `sub_borrow`. `mul_wide` takes two integers of 64 or
of 128 bits. The other two take `a`, `b` and a boolean `carry` or `borrow`. They return `sum` and
`carry` or `difference` and `borrow`.

`hash(x)` gives a `u64` for a value of any type that [`any`](#a-type-left-open) stands for, and equal values
have equal hashes: that of a struct is made of its members in their order, never of the bytes between them. It is
[the same](arithmetic.md#3-integers) on every machine and in every build. Each bit of `x` changes about half of the
high bits. `hash(x, seed)` begins from a `u64` that you give, and `hash(x)` from 0. A seed that nobody else knows keeps
someone who picks the values from picking many with one hash. As a proof of what a value was it is too weak: for that,
take the module Sha256. It is not in shaders (`E003`).

A map of the module Maps finds its keys by `hash` and `==`. It goes through them in the order in which they came and never
by a hash, so what a simulation does cannot depend on one.

`clamp(x)` uses the destination’s inclusive lane bounds, including a
parameter, result or conversion target. Without a narrower range, an
integer type supplies its limits. A result bounded by a parameter or
view length requires proof that the range is nonempty.

Three built-ins work at every width. For a number `e`, read `sum(e)` as
`(e)`. For a comparison `c` of two numbers, read `all(c)` and `any(c)` as
`(c)`. Read them this way before choosing a literal's type, checking
bounds or rounding. A module's own declarations take precedence.

For vectors the same three built-ins read all the lanes.

- `sum(v)` adds the lanes. Inside a fixed-point formula, `sum` stays exact,
  so `sum(a * b)` rounds once, as `a.x * b.x + a.y * b.y` does.
- `a == b` holds if every lane is equal, and `a != b` if any lane differs.
  `all(a == b)` says no more, and `puckc check --fix` shortens it.
  Two structs compare so by their members. A single number stands for each lane, as in `v != 0`. The other comparisons
  can be meant in two ways and say which: `all(a <= b)` holds if the
  comparison holds in every lane, `any(a <= b)` if it holds in at least one.

A constant table takes the same lists: `[[u8; wide]; tall]` is a list of rows,
`[u8; 4]` may be `"WASD"`, and `[for y in 0..3 { [for x in 0..5 { y * x }] }]`
works out rows. A block is a value where a constant takes one, in a table formula, as an element of a list and as the
whole of a typed constant: its statements run, and its last expression on each way is the value.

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

The compiler runs it as a function of its own, with the counters of the formulas around it as parameters, so a function
that serves one constant is written in its place. Outside a constant a block has no value (`S001`), and a constant
without a type is no block (`T022`). `cave[y][x]` reads one element, in shaders too, and `cave[y]`
is a view of a row where the elements are single values.

A constant table may leave its count to its list, and other constants can take
it from there: `const rails: [Rail] = [...]`, then `const arms = length(rails)`.
Such a length reads like the number written out. A table that is not exported may
leave out its type too, which its first element then says: `const all = [3, 5, 9]` is
an `[i32; 3]`.

A constant holds text, alone or as a member: `const greeting = "hello"`, and
`struct Keyword { text: [u8] role: Role }` with `const keywords = [Keyword(text = "let", role = .local), ...]`.
The texts of a table lie once in the module, each row holding where its own begins and how long it is, so that
`keywords[i].text` is a view and nothing has an address before the program runs. A table of numbers is read as a view
of them, as in `w == greeting`.

Two views of the same element type are equal if they have as many elements and the same bytes: `keywords[i].text == w`.
An array or a view of fixed length stands beside a view of any length too, on either side: with `stub: [u8; 32]` and
`pinned: [u8]`, `m.stub == pinned` is false where `pinned` has another length. Two known lengths that differ are refused (`R011`).
Their elements may not have gaps, floating-point numbers or views, as for whole arrays (`T011`). A loop over a table
that leaves at the first row whose text is one that it was given starts at that row, found by its first eight bytes and
its length, so that it costs as much for 70 rows as for one.

Constants can call local simulation functions and imports whose
[bodies travel](plan.md#1-products-and-their-keys). Each call allows
4,194,304 steps. A local function may take a constant table as a view, or a block, as in
`const all = total(v = primes)` and `const even = count(n = 9, that = (i) { i % 2 == 0 })`. Tables and constants may hold vectors or structs.
See [Angles](../src/std/maths/angles.puck) for a table comprehension.

`next_random(sea)` and `random_at(sea, j)` take [random draws](#random-draws).

Shader functions work lane by lane. `sqrt` gives zero below zero.
`fract`, `smoothstep(from, to, x)`, `pow(x, y)` for nonnegative `x`, `exp`,
`sin_turns`, `cos_turns` and `angle_turns` use device rounding. Angles are
in turns. Saturating `floor` and `round` yield `i32` or `u32`.

A floating-point overload follows its fixed-point function immediately
with the same function and parameter names. Replace fixed-point types
with `float32`. Shaders use this overload. Ticks, examples and constants
use the original. Inside functions, arguments decide first, then the
expected result.

### Random draws

`random sea` beside `state` declares a random source. A source holds no
state: each draw is a word of [Philox4x32-10](arithmetic.md#4-random-draws)
addressed by the world, the module instance, the source, the block, the
tick and the draw’s index. Nothing about a source is saved or shown.

```puck
random sea
random land timeless
random spray from foam
state { die: u32 = 1 }
tick { die = Chance.below(draw = next_random(sea), n = 6) + 1 }
```

- `next_random(sea)` returns a uniform `u32`. Each run of `begin` or `tick` counts
  its own draws from each source from zero, so the third `next_random(sea)` in a
  tick takes index 2. A draw that a branch skips moves later draws of that
  source only within that run.
- `random_at(sea, j)` returns the word at index `j`, proved in `0..=4294967295`.
  Give a draw that belongs to something its own index: `random_at(sea, i)` for
  fish `i` stays the same whether or not fish 2 drew.
- A `timeless` source leaves out the tick and the block. It takes `random_at`
  alone, with `j` proved in any `u64`, and `random_at(land, cell)` gives the same
  word in every tick, in `begin` and in `tick`. Use it for content and for
  the nth event.
- A module draws from each source either by `next_random` or by `random_at` (`T042`).
- Draws stand only in `begin`, `tick` and [scripts](#scripts) (`E005`), each of which counts its own. Functions take drawn
  words as arguments, as `Chance.below` does. `migrate` draws nothing.
- Rename a source with `from`, oldest name first. Its draws use the oldest
  name, so a rename keeps every word. Adding, removing or reordering one
  source’s draws changes no other source’s words.

The compiler refuses two `random_at`s of one source in one block that can take
the same index, and a `random_at` whose index repeats in a loop (`R019`). It
reads an index, through `let` names, as a whole constant plus whole multiples
of `for` counters, each over its range, and ignores conditions. `random_at(sea, 4 * i)` beside
`random_at(sea, 4 * i + 1)` is accepted. `random_at(sea, i)` beside `random_at(sea, i + 1)`
is refused, since both take index 1, at `i = 1` and at `i = 0`. For a
[block passed to a function](#behaviour-handed-to-a-function), the checker
treats integer parameters as loop counters. The caller must ensure the
function never supplies the same draw index twice. The author also keeps
indices of other forms distinct.

A block holds four words. Draws whose indices read as `4 * x + k` share the
block of `x`, so `random_at(sea, 4 * i + k)` for `k` in `0..4` costs one block, as
do four `next_random(sea)` before any loop or branch. Other draws cost a block each.

In `example` and `property` blocks the world is the example world. `begin`
draws at tick 1, and the calls to `tick` draw at ticks 1, 2, 3 and so on.

## 5. Node and stub code

A `ptr` expression requires a `raw module`, even for implicit conversions
from references or `Host`. This includes address arithmetic, memory access
by address, `address`, `cell`, `view_from_pointer`, `foreign` and `platform` implementations.

For every node using an entry, its `takes` list must name all other raw
modules, including indirect imports and platform implementations.
Worlds admit none.

### Memory and processors

- `ptr` converts to and from `u64`. `null` is zero. `p + n` and `p - n` are the
  addresses `n` bytes after and before `p`, for an integer of any type. `stack(64)` gives a zeroed
  local buffer (1 MiB maximum per buffer). On x86-64 the entire frame,
  including saved registers, return address and outgoing slots, must fit
  a signed 32-bit byte count.
- `Seat(p)` names the struct at address `p`, possibly with pointer members.
  `address(w.name)` locates a member. `size(Seat)` gives the byte size of
  a type or place by [layout](layout.md#2-sizes-and-alignment).
  See [data cells](abi.md#7-the-data-import-cell) for `cell context`.
- `atomic_exchange(u64, p, x)`, `atomic_add(u32, p, x)` and
  `atomic_compare_exchange(u64, at = p, expected = e, value = x)` follow
  [PIR atomic rules](pir.md#34-words-that-threads-share).
- `u32x4` loads and stores transfer 16 bytes, low lane first, at any
  address. Operators and `bswap` run by lane.
- CPU `u64x4` permits loads, stores, addition, XOR, AND, OR, NOT, constant
  shifts, lane permutations, scalar broadcast, integer conversions,
  `clamp` and multiplication with both inputs proved below 2³² per lane.
  Calls passing or returning it must inline.
- Follow the [feature checks](pir.md#36-steps-not-every-processor-has)
  for `cpuid`, `xcr0` and the SHA steps, and the
  [HostTable check](abi.md#5-the-hosttable-v1) before host calls.
  `layout(Gamepads.Gamepad)` gives the seat layout hash as `[u8; 32]`.

### Foreign calls

`entry` takes the Windows PEB or Linux address of argc and returns the exit code.
A `foreign win64` or `foreign sysv` block with a library declares imports.
Allow `as "symbol"` and `version "GLIBC_2.34"`. A final `...` takes additional
integers, booleans or pointers. Only programs, platform implementations and
library importers can declare fixed conventions or call `host.sym`.

Without a library pass the target first as `at = p`. Reserve `at` in that signature.
`foreign c` selects the platform C convention for indirect calls.
`foreign puck` takes a mapped export's fixed signature. `address(f)` gives
the local Puck address or the inbound thunk for a `win64` or `sysv` function
with a body. Match scalar arguments and results exactly. See [ABI §2](abi.md).

## 6. Arrays and references

State arrays `[T; N]` can nest and hold structs. Arrays and structs
containing them stay in place. A map is an array of rows, `[[u8; wide]; tall]`,
read as `map[y][x]`. See [a map](author.md#a-map).

- Use member defaults, otherwise zero. Ranges excluding zero need a
  valid default. Constructors may omit defaulted members. State may
  omit an initializer if every member has a default. Stack storage
  requires zero-compatible types.
- For elements without arrays, a table initializer in a state field
  or member supplies all N elements in order unless every member
  has a default. An array of arrays takes a list of rows, and a row of `u8`
  may be text of exactly its length. A single value fills an array, as in
  `stock: [u8; 3] = 5`. The name of a constant table of the
  same shape starts the field with its elements. See [enum defaults](#10-exports-enums-and-flag-sets).
- Assignment copies like-typed arrays, populations with their names, fixed-length views and structs
  containing arrays, even through references. Embedded views prevent
  copying. Equality also excludes floating-point numbers, vectors,
  addresses and padding gaps.
- `camps[i] = Camp()` gives a struct that holds arrays its start value where it
  lies, without a copy beside it: members begin with their defaults, else
  with zero, scripts in it stop, and names lead to nobody. Members can be given,
  as in `Camp(gold = 9)`, and are worked out before anything is written.
- One value fills an array, as in `camps = Camp()` or `grid = 0`.
- `own = State()` starts the whole state over, and so does `state = State()` in
  `tick`, `begin` and scripts, where the fields go by their own names. Scripts
  stop, one that writes this itself at its next `wait`. Populations are emptied:
  names from before lead to nobody. Fields can be given, as in
  `state = State(round = round + 1)`. `begin` does not run again.

A parameter `w: World` of a struct that holds arrays reads it where it lies, without a copy, and `w: &World` can write
it. A block handed to a function can take such a struct to read, too. A tick may pass a
state struct by reference only if it contains an array or lies in one
(`&cars[i]`). Otherwise pass it by value.
References in raw modules require node effect.

Across module boundaries use `&Seat` for an exported struct and `ptr`
for a private one, including the module’s own `&State`.
See [owner calls](#8-worlds) and [lifetimes](#proofs-and-lifetimes).

### Populations

A field of `state` can hold things that come and go: `flock: [Sheep; ..=200]` has room for 200 sheep and begins with none.

| Form | Meaning |
|---|---|
| `flock.Id` | the type of a member's name: an ordinary value for fields, parameters, structs and answers |
| `flock.add(Sheep(mark = 1))` | `flock.Id?`, or `none` if there is no room. A line of its own drops the answer, and in an `example` it says that there was room |
| `flock.remove(id)` | whether it was there |
| `flock.clear()` | removes all |
| `flock.count` | how many there are |
| `flock[id]`, `&flock[id]` | the member, or the way of failure (`else`, `if let`) if it is gone |
| `for sheep in flock` | each member |
| `for (id, sheep) in &flock` | each with its name, to change it |

- `property(of: flock, id: flock.Id)` draws the members and a name. `of: &flock` lets the block change them. What failed reads
  `of = [none, Sheep(mark = 3)], id = 1`: `none` is a place whose member has gone, and `id` the first who had place 1.
- A name is of one member of one population for good, also where two instances of a module each have a `flock`. When that member is removed, the name leads to nobody, also when another takes its
  place. A name begins as nobody's, which `leader = none` and `leader == none` say too, and it can be compared, stored and saved.
  Only `add` and loops give names. `id.slot` is below the
  size of the population, so that an array beside it needs no `else`: `beyond[id.slot]`.
- In a pass `if let sheep = shown(flock[n])` gives the member at place `n`, if one is there. What moves is drawn between two
  ticks only while it is the same member.
- A member is added at the lowest free place, and a loop goes in the order of places. It visits the members that lived
  when it began and still do when their turn comes. What the body adds is not visited.
- A loop costs what the living cost, and a look at one word for each 64 places. A loop that adds members notes their names first.
- After a removal no reference to a member of that population is used any more (`E014`), since it can be the one that went.
- Members can have [scripts](#scripts), as in `flock[id].graze(bites = 3)`.
- A member can hold arrays, such as `orders: Queues.Queue(Order)`. `add(Unit(side = 1))` makes it in its place, and
  `add(other)` copies one that lies elsewhere. It is not a value then: `for u in units` and `if let u = units[id]` name it where
  it lies, to read, and with `&` to write. So it ends with a removal like any reference,
  and with a call through the input of the module that has it.
- A population has at most 131,072 members, and no views in them. A member can hold a population of its own, whose members
  hold none: `ships: [Ship; ..=20]` with `crew: [Sailor; ..=8]` in `Ship` gives each ship a crew. A name of one crew leads
  to nobody in another, nor in a ship that takes the same place later. The members of such a crew have no scripts (`T048`),
  and a local population cannot hold such members (`T048`).
- A struct can have one: `struct Camp { gold: u32 = 40 army: [Unit; ..=100] }` and `camps: [Camp; 8]` give each camp an
  army of its own, so all units of camp 3 are `for unit in camps[3].army`, whatever the other camps have. The type of a
  name is `Camp.army.Id`, or `Kinds.Camp.army.Id` from another module, and a name of one camp leads to nobody in another.
  A function takes the whole struct, `to: &Camp`, or the population alone, `of: &Camp.army`. `camps[3] = Camp()` removes
  all of its members. Such a struct lies only in the state. It is not copied whole, since the names of its members are of
  that one alone. Its members have [scripts](#scripts) as those of a population of the state do, `script heal(unit: &Unit)`,
  also in the form that takes the member's name.
- A block can declare one as a local: `var units: [Unit; ..=8]` begins empty, on the stack, and ends with its block. Its
  names are of its own type, so none is kept beyond it, and its members cannot have scripts (`T048`), which wait beyond it.
- A function takes the population itself, by the name of its field: `fn nearest(of: flock) -> flock.Id?` to read, and
  `fn cull(of: &flock)` to change it, called with `of = flock` and `of = &flock`. A member at hand stays at hand beside a
  function that only reads. A block handed to a function neither adds to a population that the call passes nor removes from
  it (`T036`): let it answer, as in `cull(of = &flock, goes = (s) { s.at > width })`.
- Names mean something in their own world, in every module of it. Another module writes their type `Pond.fish.Id`. A value that a world [asks with](#ports) goes with names
  that are nobody's, and no answer or export of a world has one.
- A place serves 4,294,967,295 members and then no more, so no name ever comes to mean another.

An edit can rename the field with `from`, give more room and change the element. Less room is refused while a member
lives beyond it. In `migrate` a population holds the members that were carried over, and `add`, `remove` and `&flock[id]`
work as in a tick: `for i in 0..8 { if let s = old.flock[i] { flock.add(s) } }` makes one of an array. There a population moves whole, and
its names go on: `camp.army = old.army` and `leader = old.leader` put a field into a struct.

```puck
state { flock: [Sheep; ..=200] leader: flock.Id }
tick {
  for (id, sheep) in &flock {
    sheep.at += sheep.pace
    if sheep.at > width { flock.remove(id) }
  }
  let first = flock[leader] else { return }
}
```

## 7. Nodes

A [node](../src/node/scheduler.puck) declares `os` (`windows` or `linux`),
an `entry` module instance exporting [`run`](abi.md#entry-points), and module
instances without inputs, ticks or passes. The second parameter of `run` may be
`&State`. `worlds` limits concurrent worlds and `retiring` limits plans
retiring together. Declare [pools](budget.md#5-node-pools-and-admission)
for code, gpu, scratch, staging and worlds.

## 8. Worlds

Worlds and nodes share a namespace. A world declares a rate dividing
50,400, seats, module instances and a [budget](budget.md). Bind inputs
by name. Give repeated instances distinct names. Rename with `from`
to preserve state. Removing an instance drops its state.

`begin` and `tick` see state, inputs and constants. Writes take effect
immediately and persist. See [execution order](plan.md#4-one-tick-in-order)
and the [ferry example](author.md#give-the-ferry-a-key).

**Owner inputs.** `input keys: Keys` imports `Keys` and binds an earlier
module instance. Only the owner writes its state. `export state` permits
direct reads, including `shown(keys.key)` in a pass.

- An owner call supplies the first `&State` argument implicitly, runs
  immediately and cannot return a view. Functions may take module
  instances as parameters.
- In the owner’s tick, a call taking `&state` must occupy a statement,
  `if` condition, binding value or assignment value on its own. The tick
  writes state fields before the call and rereads them afterwards. Prior
  proofs about them expire on every exit, including `else`.

**Number inputs.** For `input speed: fixed64 in 0..=10 = 1.5`, a world
may override the default with `fast: Lift(keys = Keys, speed = 3)`.
Supply a literal or exported constant. The argument is required
when the input has no default. Allowed types are numbers, vectors, booleans and
enums without payloads.

`begin`, `tick` and passes read the value directly. Pass it to functions
as an argument. Checking covers the full declared range, so lengths,
ranges and constants cannot depend on it. A change takes effect with
the next plan and leaves existing state intact.

### Scripts

A `script` is code of the module that can wait. It reads and writes state, draws and calls like a `tick` block.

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

- What a `where` says of the parameters is proved at each start and known until the first `wait`, as in
  `script pay(bag: u32, taken: u32) where taken <= bag`. A script that was started before an edit of its `where`, and breaks it, does not begin.
- `wait n` goes on `n` ticks later, for `n` proved at least 1. `wait n seconds` takes the nearest number of ticks at the world's
  rate, at least one. `n` may be a fraction. In an `example`, which has no world, a second has 60 ticks.
- `wait until c` first tests `c` in the next tick and repeats the test each tick until it holds.
  Every `wait` suspends only that script. On resuming, it continues in the same branch
  and loop iteration without repeating the tests that led there.
- `knock(at = 2)` starts the script. In a function, write `own.knock(at = 2)` with a parameter `own: &State`. A start only marks the
  script: its first part runs after the `tick` block of the same tick, or of the next tick if another module starts it later.
  Starting a script that runs starts it over. `begin` can start one too.
- After the `tick` block, even if that returned early, the scripts that are due go on, in the order of their declaration. A script that
  starts one declared before it starts it in the next tick.
- `knock.stop()` ends it where it stands, and `return` ends it from within. A script that starts or stops itself, also through a
  function, is refused (`E016`), but for the members of a population.
- `knock.running` says whether it runs. `knock.ticks_left` is the number of ticks until it goes on, or 0. A function can ask only `running`,
  since `ticks_left` needs the world's tick. A pass reads `shown(knock.running)` and `shown(knock.ticks_left)`.

**What it returns.** A script with a result, such as `script knock(at: u32) -> bool`, returns a value on every path (`A007`). `knock.answer`
is `none` from its start until it returns. Then it holds the value until the next start, or until `stop()`.
With `export` [other worlds ask for it](#ports).

**A part that something can end.** `until c { ... } else { ... }` runs its block until `c` holds, and
`until 3 seconds { ... }` (or `ticks`) until that time is over. The `else` can be left out.

```puck
script cast() {
  let before: u32 = pulses
  until staggered {
    for i: u32 in 0..4 {
      wait 0.5 seconds
      pulses = sat(pulses + 1)
    }
  } else {
    pulses = before
  }
}
```

- The end is asked where the script enters the block, and in every tick in which it waits inside. When it has come,
  the script leaves the block from wherever it waits, also out of loops and branches, and runs the `else` in that tick.
  A block that ends by itself skips the `else`.
- Of several `until` around one `wait`, the outermost is asked first. If it ends, the inner ones and their `else` do not run.
- The condition is asked again after each `wait`, so a local that it reads is kept like one that code after the `wait`
  reads, and declares its type (`A013`). A local of the block is gone in the `else`.
- While a script waits inside an `until`, it goes on every tick to ask, so its `ticks_left` is 1 there.
- `until` stands only in a script (`E015`).

**One for each.** With a first parameter `car: &Car`, each `Car` in an array of the state has a script of its own.

```puck
struct Car { floor: u32 in 0..4 = 0 open: bool = false }
state { cars: [Car; 2] }
script ride(car: &Car, to: u32 in 0..4) {
  while car.floor != to {
    wait 0.5 seconds
    car.floor = if car.floor < to then min(car.floor + 1, 3) else max(car.floor - 1, 0)
  }
  car.open = true
  wait 2 seconds
  car.open = false
}
tick { if not cars[0].ride.running { cars[0].ride(to = 3) } }
```

Start it, stop it and ask it on the struct that is meant: `cars[i].ride.ticks_left`, or `car.ride(to = 1)` in a function with `car: &Car`. They
go on in the order of the array. Each draws words of its own with `next_random`. The script is part of its struct: writing a new
value, as in `cars[i] = Car()`, stops it, and a copy goes on where the first one stood. The struct lies in arrays and populations of its own
module, not in an optional value or an enum, and cannot be passed to another world.

**One for each member.** Members of a [population](#populations) have scripts in the same way. The first parameter can be the name of the
member, as in `for (id, sheep) in &flock`, if each `Sheep` with the script lies in `flock`. No start gives it.

```puck
struct Sheep { at: i32 = 0 fed: u32 = 0 }
state { flock: [Sheep; ..=200] }
script graze(id: flock.Id, sheep: &Sheep, bites: u32 in 0..=40) {
  for i in 0..bites {
    wait 1 second
    sheep.fed = sat(sheep.fed + 1)
    if i == 20 { if let lamb = flock.add(Sheep(at = sheep.at)) { flock[lamb].graze(bites = bites) } }
  }
  flock.remove(id)
}
tick { if flock.count == 0 { if let first = flock.add(Sheep()) { flock[first].graze(bites = 40) } } }
```

- `flock[id].graze(bites = 3)` needs no `else`. Nobody has a script that runs: to start or stop the one of a member that is gone does nothing,
  its `running` is `false` and its `ticks_left` 0. So `wait until not flock[boss].fight.running` also ends when the boss is gone.
- With the member goes its script. A script that removes its own member runs on to its next `wait` or its end, without the member
  (`E014`), and no further.
- They go on in the order of places: those that were due when the first of them went on, and still are when their turn comes. What
  one of them adds, or starts where nothing was due, begins in the next tick, whatever place it has.
- A script can start itself for another member. If that was its own after all, it runs on to its next `wait`, and starts over in the next tick.
- A tick does not look at a member that waits for a time: for each 64 places the state holds a word that says when the first is due, and
  only these are read. A member that waits `until` something is asked in each tick.
- A struct with a script lies in a member itself, not in an array that the member holds.

**What is kept.** One script runs once at a time. The tick at which it goes on, the `wait` at which it stands and the locals that it reads
later are state: saved, hashed and replayed. So a local that is read after a `wait` declares its type (`A013`), and it cannot be a view
or a reference. A counter takes the range of its ends if they are constants, typed locals or state fields, and else declares its type.
Nothing is written while a script waits for a time.

**What is known after a `wait`.** Other code has run, so nothing that was checked of the state before it holds any more. Locals keep the
ranges that they declare.

**Loops.** A `while` in which each path waits needs no `bound`, so `while true { ... wait 1 second }` stands. Otherwise `bound N`
counts the turns of one tick (`R009`). Only a script can wait, not a function that it calls, not the `else` of a `let`, not a loop
over the members of a population and not a block handed to a function (`E015`).

**Edits.** A script goes on at the same `wait` after an edit. A `wait` is known by its text without numbers and by its place among those
of the same text, so another time keeps it. Adding or removing one of the same text, or keeping another local over it, makes it a new one.
A script that stood there stops, and `puckc run` says which. In a plan for players such an edit needs `migrate { knock.stop() }`
(`LAY07`). A `wait` that has begun keeps its tick, also if the time or the world's rate changes.

### Ports

A world changes only its own state. It sees another world through what that one
exports, and asks it for the rest. `export` names a state field or a function of an
instance, and `port` connects it to an input in another world. `puckc run` starts both.

**Read.** `export level = Tide.level` shows a state field. The module must `export state`.

```puck
input sea: fixed64?                         // port sea from tide.level
tick {
  let level = sea else { return }
  height = max(level, bed)
}
```

The input is an optional value of the exported type: a number, vector, `bool`,
enum, a struct of them, or an array. It is `none` until the
other world has run and its export has arrived. Then it holds that world's state
after its last completed tick, never one of the same instant. If the other world [stops](plan.md#a-tick-that-fails),
the input is `none` again until that world goes on. A slower world gives the same value several times, and a faster
one skips some.

```puck
input heights: [fixed64; 4]?                // port heights from boats.heights
tick {
  let boats = heights else { return }
  for i in 0..4 { highest = max(highest, boats[i]) }
}
```

An array is read where it lies, so `boats` is a read-only view of four elements. Both
worlds declare the length, which bounds what crosses in a tick. The reading world holds
it in its input, so a long array counts in its `cpu` [budget](budget.md). An array
inside a struct cannot be exported. Make it a state field of its own.

**Ask.** `export cast = Tide.cast` lets other worlds ask for a function that takes
`&State` first and an `asker`. The world that exports it decides. It runs the function
on its own state, like any other caller.

```puck
export fn cast(own: &State, rod: asker in 0..160, size: u32) -> u32 {
  let caught = min(size, own.fish)
  own.fish = own.fish - caught
  return caught
}
```

`rod` is the number of the asker. The asking world cannot choose it and keeps it for
good. Its range says how many askers there can be. For a caller in the same world `asker` is
a plain `u32`. In the asking world, the input has the function as its type.

```puck
input net: Tide.cast                        // port net from tide.cast
tick {
  if let caught = net.answer { hold = sat(hold + caught) }
  if lowered and net.ask(size = 20) { casts = wrap(casts + 1) }
}
```

- `net.ask(...)` takes the other parameters by name. It returns `false` and asks nothing
  while the last question has no answer. Nothing else is lost or refused.
- `net.answer` is `none` except in the one tick in which the answer arrives.
- `net.waits` is true while a question has no answer. `net.question` keeps the last one.

An array gives a question to each of many. All 40 can ask in one tick, and each is answered
or waits on its own.

```puck
input rods: [Tide.cast; 40]                 // port rods from tide.cast
tick {
  for i in 0..40 {
    if let caught = rods[i].answer { hold = sat(hold + caught) }
    if rods[i].ask(size = 5) { casts = wrap(casts + 1) }
  }
}
```

Each place of the array is an asker with a number of its own, so the `asker` of `cast` counts
places, not worlds. The compiler refuses a range that is too small for the worlds that it knows.

**Ask for what takes time.** An exported [script](#scripts) answers when it returns.

```puck
export script carry(who: asker in 0..40, to: u32 in 0..9) -> bool {
  while floor != to {
    wait 1 second
    floor = if floor < to then min(floor + 1, 8) else sat(floor - 1)
  }
  return true
}
```

- The world that asks declares `input lift: Lift.carry` and reads `lift.answer`, as for a function. `lift.waits` is true until the script
  has returned. A place has one question at a time: `lift.ask(...)` returns `false` until then, and between two questions `lift.answer` is `none`.
- The script runs for one asker at a time, and the others wait. When it has returned, a draw decides who is next.
- Without an `asker`, one place of one world can ask for it.
- Only other worlds start it, and it ends by returning (`N009`). An `example` starts it with `own.carry(who = 0, to = 3)` and reads `own.carry.answer`.
- If an edit removes the `wait` at which it stood, it begins again with the same question. What it did to the state until then stays.

**Start a world.** With `new` in the port, each question starts a world of its own, and the world ends with the answer.
Eight duels go on at a time in this hall:

```puck
input duels: [Duel.play; 8]                 // port duels from new duel.play
tick {
  for i in 0..8 {
    if let winner = duels[i].answer { wins[winner] = sat(wins[winner] + 1) }
    if duels[i].ask(red = next, blue = next + 1) { next = (next + 2) % 100 }
  }
}
```

- `duel` is a world like any other, whose exported script or function gets one question. `duels[i].waits` is true while that
  world runs. Its last tick is the one that answers.
- It has state and [random sources](#random-numbers) of its own, and is saved with the world that asked. The same seed starts the same worlds.
- `port floor from hall.floor` in `duel` reads the hall that started it. It cannot ask that hall: return what the hall needs to know.
- A started world can start others. `duel` itself does not run, and a port without `new` cannot name it (`W015`).
- Memory and time decide how many worlds run at once, and a node has places for 4,096. If one of these runs out, the question
  waits until a world ends.
- A started world whose tick fails stops like any other. `waits` stays true, and your next edit lets it go on.

What both worlds can count on:

- A question is decided once, and its answer arrives once. At equal rates it arrives two
  ticks after the question. Do not count on the number of ticks: another world can be
  slower, or on another machine.
- The deciding world takes every question that has arrived, one after another, before
  its own modules tick. A draw decides the order anew in every tick, so nobody always comes
  first.
- Worlds that run together are saved together. After a crash both go on from one instant,
  so that neither keeps what the other has not given.
- A question to a world that is stopped or absent waits until that world runs again. An answer that was decided
  before the world stopped still arrives. If
  more ask than the range of `asker` has numbers, the last ones wait too.

A function that can refuse says so in its result. For `take(...) -> Card?` the answer
holds a `Card?`, which is `none` if the table keeps the card:
`if let answer = table.answer { if let card = answer { ... } else { ... } }`.

One port of a world asks for a function. To try both sides in an
[`example`](#documentation), take `let net = stack(Tide.cast)` and pass `net = &net`, or
`let rods = stack([Tide.cast; 40])` and pass `rods = rods`.
See [what crosses between worlds](input.md#5-ports).

**Hand over.** A module asks a second world of its own kind by naming its own function:
`input beyond: [enter; room]`. In the [meadow](../worlds/meadow/meadow.puck) sheep that walk
off one strip go on in the next, several in one tick.

```puck
if let taken = beyond[i].answer { if taken { flock[i] = none } }
if at == width and not beyond[i].waits { beyond[i].ask(sheep = sheep) }
```

Pass the thing as a parameter, let it stand still while `waits`, and drop it only when the
answer says that it was taken. From the decision until the answer both worlds hold it, for a
tick or two. After that exactly one does, also across saves, crashes and edits. What is still
missing for this is listed [with the format](input.md#handing-a-thing-over).

**Edits.** `puckc run` plays the worlds of its paths [together](../bootstrap/Compiler/README.md#playing-worlds)
and takes edits while they run. Change an export and the worlds that use it in the same save. If one of them does
not fit, the compiler says so and all worlds keep running as they were. Otherwise all of them switch between two
ticks, and answers already decided arrive first.

- A state field that changed is read anew from the next tick on.
- If the parameters or the result of a function changed, a question that was not decided yet is
  withdrawn: `net.waits` is false, no answer comes, and the world can ask again.
- Rename the export of a function with `export fish = Tide.cast from cast`. Otherwise its worlds would lose their
  numbers.

## 9. Interfaces

Import a declared interface by name. A module names it after `implements`.
See [Os](../src/os/os.puck) for a platform contract and
[plan §1](plan.md#1-products-and-their-keys) for binding.
Neither side exports types or constants. Interface signatures exclude structs
and enums. Functions default to node effect. A `pure` implementation may use
scratch. Floating-point operations require a floating-point type in the signature.

## 10. Exports, enums and flag sets

`export` exposes a function, constant, struct, enum or flag set.
Qualify names with the defining module. Identically named types in
different modules remain distinct. Export dependent types too.
Function boundaries admit numbers, vectors, booleans, addresses, enums,
structs of those without arrays, struct references and [views](#11-views).

An unnumbered enum has 1 to 256 variants. In `enum At { shelf deck(u8 in 0..4) }`,
`.shelf` has no payload and `.deck(3)` carries an integer. Qualify as
`At.shelf` when the type is unknown. Payloads may be numbers, vectors,
booleans, enums or structs of these without arrays. Equality compares
variant and payload. Enums have no ordering.

`match` covers every variant without `else`. A match arm lists one or
more unqualified variants or binds one payload by value (`deck(d)`).
See [payload references](#proofs-and-lifetimes).

In state, initialize enums even inside structs. One initializer fills
nested arrays (`rows: [[At; 4]; 2] = .shelf`). For [migration](layout.md#7-zeroing-and-what-migrations-derive),
`slot(u8 in 0..4) from deck` retains the payload. `shelf from deck()`
discards it. Keep the parentheses in later edits. A new payload needs
a default for old saves, as in `shelf(u8 = 5)`.

Only numbered enums (`enum Exit: u32 { good = 0 refused = 1 }`) convert
to and from their declared integer type (signed or unsigned, 8 to 64 bits).
`Exit(n)` is the variant where `n` is proved to name one, as
`Suit(i / 13)` does for `i` in `0..52`. Otherwise it returns `none` for an
unknown number. Store the integer in
structs filled by the OS or a driver.

A flag set (`flags Use: u32 { read = 1 write = 2 }`) admits every underlying
integer, converts both ways and supports `| & ^ ~` within the same type.
`retired execute = 4` reserves a removed flag.

## 11. Views

### Access

A view `[T]` permits reads. `&[T]` also permits writes and passes as either
kind. Read-only access extends to nested views. Parameters `[T; N]` and
`&[T; N]` require exactly N elements, proved or checked. A fixed-length view
can pass to an unsized parameter. `length(v)` counts elements as `u64`.
`size(v)` counts bytes, at most 2³² − 1.

Slice a table or array with `v[..]`, `v[a..b]`, `v[a..=b]` or `v[a..]`.
Write zero for a prefix. Indices and endpoints must be nonnegative
integers. A slice is read-only unless a writable view is requested,
explicitly with `&v[..]` or by context. `&v[i]` refers to a struct element.
Overlapping views observe writes in statement order.

`stack([T; N])` gives a writable buffer up to 1 MiB, its numbers zero and the
members of its structs at their defaults. Its length may be
known only when the code runs, as in `stack([u64; length(items)])` after
`if length(items) > 1024 { return false }`: the frame has room for the proved
limit, and only the part in use is cleared. So a function makes its own
scratch room and its caller need not know of it. Use state
element types in simulation. `stack(Cursor)` gives a struct in place. Pass it on as `&cursor`.
Raw `view_from_pointer([T], p, n)` and its writable form check the byte count.
The caller guarantees address, alignment, contents and lifetime.
`address(v)` recovers the address. On integer views `load` and `store`
access unaligned little-endian bytes at the start as integers, integer
vectors, enums or flag sets.

### Room from a source

`room([T; n], &source)` gives a writable view of `n` values of `T`, whose bytes are all zero, in memory that a
source gives: a `Memory.Source` of [std](../src/std/README.md), such as the member `source` of an arena.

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

- A source may have no room, so the call takes an `else`, or stands in `if let` (`T032`). The `else` is also taken
  where `n` values are more than the 4,294,967,295 bytes of a view.
- Unlike `stack`, it gives zero bytes and not the defaults of a struct. So zero has to be a value of `T`, and `T`
  holds no view (`A003`).
- `room([T; n], &source, old)` makes the room of `old` as long as `n` says. `old` is a writable view that the same
  source gave. The elements that both lengths have stay, and the rest is zero. Use the new view from then on, since
  the room may have moved. With an `n` of 0 the source takes the room back: `let _ = room([T; 0], &source, old)`. Where
  the `else` is taken, `old` is as it was.
- The view is good until the source takes the room back: an arena when it is reset below the room or closed. The
  checker does not follow this.
- It is node code. A world cannot make room (`E002`), and a view of it lies in no state. A test makes room in an arena
  over a buffer of its own: `Arenas.over(of = &arena, room = stack([u8; 1024]))`.
- Any module can call it with a source that it is handed. Only a `raw` module can make a source: the addresses of two
  functions, and of what they work on ([`Memory`](../src/std/memory/memory.puck)).

### Failure

Prove each access or end the binding or assignment with `else`. The first
failed access, `view_from_pointer` or range check, or a call returning `none`,
skips the assignment and enters the block. Leave by `return`, `break` or `continue`. Successful checks hold for
later statements. Only fallible expressions allow `else`. Returns, conditions and operands behind
`and`, `or` or `then` require proof.

`let _ = e` waits for no value, so it needs no `else` where `e` is an optional value or a `room`. What `e` reads
still requires proof.

A call that stands alone, `step(at = i) else { missed = true }`, takes the `else` in its place where a check of it fails. No
name waits for a value there, so the block need not leave.

Before `else`, integers are [exact](#operators-and-loops). In `gold = gold + found - spent else { return }`,
only the final result must fit the type of `gold`, and in `half(v = a * b)` the
product must fit `v`. In `half * (a + b)` with `half: fixed64`, the integer sum
must fit `fixed64`. Failure takes the `else` branch.
Lanes of a vector still require proof, except inside `sum`.

- A function returning `T?` gives a value or `none`. T may be a scalar,
  vector, view, enum or struct without arrays. Another function returning
  an optional value may return the call directly.
- State, structs, arrays, parameters and variables can hold optional
  values of [enum payload types](#10-exports-enums-and-flag-sets).
  The default is `none`. Assign a value or `none` and test with `== none`,
  which also asks a call and a member of a [population](#populations).
  A call whose result may be missing equals a value where it is there and equal: `previous_prime(n = 3) == 2`.
- `if let x = v[i]` binds only on success and permits an `else` block.
  Stored optional values and calls returning them work likewise.
- In a binding, assignment or return, `a else b` gives `b` where a check of
  `a` fails that a block would guard: `map[y][x - 1] else 0`,
  `coins - price else 0`, `find(k = a) else find(k = b) else 0`. In brackets
  it stands wherever a value does, as in `half(v = (map[y][x] else 0))`. Each is
  worked out only if the one before it gave no value.

### Proofs and lifetimes

Beyond [inferred ranges](#how-the-checker-infers-ranges), the checker tracks
`a + k <= b` between integer names, including lengths of named views.
Value-preserving conversions retain the name. Bind products, calls and
lanes before comparing them.

- Comparisons constrain both branches. `let x = y + k` establishes
  equality. An upper bound of `min(y, z)` implies both bounds.
- A bound against a difference bounds the sum: `taken <= 4 - bag` gives
  `bag + taken <= 4`, also through `let space = 4 - bag` and `taken <= space`.
- What lies under both sides of a `min` lies under it, what lies over both sides of a `max` over it, and `clamp(x, a, b)`
  between `a` and `b`. So of `low = clamp(x, s.low, s.high)` and `high = clamp(y, low, s.high)` it is known that `low <= high`.
- `a + b` is at least `a` plus the lower limit of `b`. For nonnegative
  `b`, the slice `v[a..a + b]` has length `b`.
- Relations add up, over sums of any number of names: `a + b <= n` and `n <= m`
  give `a + b <= m`. They outlive a name in the middle that is written.
- A relation between names that a loop writes holds in each turn and after the
  loop if it holds before it and one turn leaves it standing, also where the
  turn ends in `break` or `continue`.
- For `low <= high`, `low + (high - low) / 2` lies between the two, and below
  `high` if `low < high`. So does `(low + high) / 2` of nonnegative numbers.
- For nonnegative `a` and `b`, `a / b`, `a % b`, `a >> n`, `a & b` and
  `a - b` are at most `a`. For positive `a`, `a / 2` is less.
  Also `a % b < b` and `(a & b) <= b`.
  `max(a, b)` keeps any common upper bound. If `a` is below 2ⁿ,
  `(a * b) >> n` is at most `b`, strictly less for positive `b`.
- What a nonnegative number is divided by, taken as often again, stays
  within it. With `let n = length(v) / 4`, `2 * n` and `4 * n` are at most the
  length, as `length(v) / 16 * 16` is, and `n * 3 + i` is less for `i` below
  `n`. So `k * 64 + 64 <= n` holds inside `for k in 0..n / 64`. The divisor
  is a constant, and `n >> 2` divides by 4. The
  [iteration limit](#operators-and-loops) is separate.
- `let s = v[0..n]` gives `length(s) <= n`. A slice retains a length
  bound for a constant start or two offsets from one name (`v[n - 8..n]`).
- The limits of `clamp` may move together, as in `clamp(y, mid - 4, mid + 4)`.
- A `let` made under a condition says later which way it went. After `let next = if at < n then s[at] else 0`, a `next` that is not 0 says
  that `at < n`, as `last` does after `let last = at >= n`. That holds until a name in the condition may be written.
- `wrap` and `sat` establish no relations. A `for` counter retains its
  original bounds only inside the loop.

Bind references and fixed-length views only as parameters or inferred `let`
bindings. A view can lie in a struct, and that struct in what another view
shows, as deep as you like: `struct Level { rest: [u8] }` and
`struct Room { levels: &[Level] }`. Views cannot occur in state, inputs,
constants, cells or foreign calls.

A view must not outlive the buffer that it shows. A function’s buffers must
not escape through a return, a store or another argument to the same call
(`E011`), and what a block is given to read in its place ends with the block.
Of a call the checker sees only the types. It takes the call to return, and to
store wherever its arguments let it write, any view that it can reach through
its arguments. With `struct List { items: &[Level] }`, a call
`push(to = &list, rest = stack([u8; 64]))` is refused where `list` comes from
the caller.

`if let b = &brick[i]` and `match &key[k].at` bind a struct payload in place
inside an array or behind a reference. The reference expires on any
possible write to the enclosing enum or optional value, even at another
index. This includes passing writable storage containing that type, and
running or passing on behaviour that this function was given (`E014`).
A call cannot take both that storage and the reference. An assignment
through the reference must keep it valid until the store.

## Form

`puckc format` is idempotent. It preserves open blocks, member grouping,
the rows of a list written one below the other, single blank lines and
four-space-indented documentation. It breaks outer constructs first and
formats `if` branches alike. Indentation is two spaces per level. Only indivisible literals and line comments exceed 120 columns.

## Documentation

Use [`///`](words.md#comments) on modules, exports, interface functions
and exported types’ members, variants and state fields. Backtick names
must resolve locally, in an import or in the language. Use backticks for
names containing underscores. Capitals are exempt.

Any number of `property` and `example` blocks may follow a function, constant, `script`, `begin` or `tick`
in any order, with a function’s `workload` blocks last.
Each test runs alone. In an `example`, `property(...)` calls the nearest preceding
`property` of the same declaration.

A test is written like the body of a function that returns a `bool`, with
`if`, `match`, `while`, `var` and an early `return`. Besides, a line that is a
condition is tested where it stands: where it does not hold, the test fails
there. `return x == 0` tests that condition and ends the test, `return true`
ends it where nothing more is to be tested, and a test that reaches its end
holds. `let h = half(x = x) else { return }` fails where there is no half.
Write one condition or statement per line, and continue inside brackets or
before `and` or `or`. In a `workload`, a condition that does not hold and a
`return` draw another case.

```puck
property(x: u32) {
  if x == 0 { return true }
  let h = half(x = x) else { return x % 2 == 1 }
  h < x
  h * 2 == x
}
```

In either block, [`stack(State)` and `stack(Keys.State)`](author.md#give-the-ferry-a-key)
start local and owner state with defaults. Initialization
runs `begin` with inputs at rest unless it reads an owner or the example
calls it explicitly. Call only this module’s `begin` and `tick`, passing
`own` first and every owner input read. Omitted seat inputs are at rest.
Number inputs read by these calls need defaults. Calls may reach concrete
modules in the same sources, node code among them. They exclude the host,
the functions of a library, cells, `unbounded` loops and optional CPU
instructions (`X002`). A call through an address runs the function that lies
there. A test that reaches the host, a library or an interface in another
module or through an address ends there and fails.

`property` accepts numbers, vectors, booleans, enums, structs, optional
values of these types, read-only views of them and [populations](#populations). It draws 400 repeatable cases,
for a single number after its edges, and then tries all inputs if there are at
most 400 or if they take at most
[2³⁰ interpreter steps](../bootstrap/Compiler/Products/Trials.cs), reckoned from
the first four cases. A million inputs of a small function fit. Each variant of
an enum comes equally often, with a payload drawn like any other value. A view
gets up to three elements, a number of them that the code names or one more or
less, up to 39, or as many as the view before.

Both blocks run as machine code, in a process of their own. Where
a module has other code for ISA 2 ([targets](abi.md#1-the-puck-abi)), they run as
this processor runs them and as every other does. What fails there runs
again in the interpreter, which explains it. The same source is tried on the same
inputs and gets the same answer on every machine that runs Puck code, however
busy. The clock decides one thing: a block that takes ten seconds of processor
time without an end fails.

`check` runs `property` and `example`. On success it reports what ran or came
from the cache, unless `--json` was requested. Like `serve` and `run`, it
distinguishes `property` tests tried on all inputs from those tried on drawn
inputs. `build`, `compose` and `link` check without running.

`puckc plant` asks what the blocks would miss. It plants one simple mistake at a
time in the constants and functions of a module: a comparison moved by one or
turned, a sum for a difference, `min` for `max`, a number one off, a branch taken
the other way. It tells each that no block notices, with an input for which the
function then answers otherwise, and names the functions that no block reaches.
Private functions that only the blocks call are left as they are.
Write the sentence that says which answer is right. A mistake
for which no input shows a difference may be none, and is only counted.
So is one that shows only for inputs which the sentences about the function pass
over, as `n % 2 == 0 or ...` does: there the author promises nothing.
`--all` lists both.
`serve` and `run` try affected cases after publication. With `--ticks`,
`run` tries them at the end and exits with 1 if one fails.
Errors confined to documentation, examples, properties or `workload` blocks leave
products and build keys unchanged and allow live updates.

### What a function usually gets

`usual [name](parameters) { lines; the call }` follows a function or its other
blocks and states what callers usually pass, for its
[estimated time](budget.md#2-the-plans-budget-section). Each parameter is drawn
independently by a seeded generator, uniformly within its range, with each
vector lane drawn separately. Parameters may be integers, fixed-point numbers,
their vectors, or `bool`.

```puck
workload(x: u64 in 0..1048576) { align_down(x = x, to = 64) }
workload(axis: fixed64x3 in -1..=1, turns: unit64 in -1..=1) {
  let q = about(axis = axis, turns = turns) else { return }
  inverse(q = q)
}
```

- The preceding lines prepare the arguments before timing. Only the final call is
  timed, and its result is kept, including `none`. The last line calls the function
  the block follows, or binds it with a typed `let` such as `let m: u64 = ...`
  when only the return type selects the version.
- A number or constant written in the call is compiled into it, as a caller’s
  would be. A drawn value never is: ranges govern drawing only, and the callee
  cannot use them as facts.
- A `return` or a false condition draws another case. A block that rejects more
  than half its draws is refused. Writing `bench`, `benchmark`, `workload`,
  `typical` or `profile` before a block suggests `workload`.
- Each block is timed alone. A function with more than one block must name each.
- A block is a claim about real calls: the law `usual/records` checks it against
  the worlds’ [recorded calls](budget.md#2-the-plans-budget-section). A block whose comment begins
  `Gallery model, not recorded` names the gallery code it rests on instead, and is held by reading.

## Diagnostics

`puckc check --fix` applies only [edits marked `fix`](words.md#messages).
`--json` writes one object per diagnostic. With both flags, each line
describes a remaining diagnostic in the edited file. The composer keeps
format error codes.

`also` groups uses of a missing name. Further errors can surface after
a correction because the checker suppresses dependent diagnostics.

`puckc explain` lists diagnostic codes. For a code with several examples,
`puckc explain T011` shows each rejected program and its correction on one
line. Choose a case such as `puckc explain T011.stack`, or a code with one
example such as `puckc explain R001`, to see the compiler’s message.
The examples are files in [explain](../explain/says.txt), built into `puckc`: `says.txt` says what each code
means, `CODE.puck` is refused and `CODE.fixed.puck` corrects it. `front/explained` checks that each example
reports only its own code, that the correction passes, and that each file there belongs to an entry.

A file whose comments say what the check says of it is a [case](../cases/README.md): `// says R001` beside a line expects
that diagnostic there, with how its edit is trusted and texts that it holds, and `// edits mend it` that its edits make a
program that checks. `puckc check` of a case passes when the check says what the case says, and `--fix` leaves the case as
it is. `puckc check --each cases` checks each file there as a program of its own, and `puckc check --say <path>` writes what
the check says into a file. A code block of a page that begins with `module` is a whole program, and `--each` checks it;
each paragraph of another block has to read as a part of one.
