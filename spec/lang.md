# Language reference

Use this reference to read a Puck program, check the types and effects of
an operation, or diagnose a rejected program. For a complete first project,
see [Make a world](author.md). For a shorter introduction, see
[Puck in one page](syntax.md).

A module groups declarations. A [world](#8-worlds) connects module instances
and runs their simulation code in discrete steps called *ticks*. A graphics
or compute [pass](#passes) can read snapshots of that state to produce a
frame. The distinction matters for replay. Simulation must reproduce the
same state from the same build, seed and tick inputs. Presentation can
use floating-point operations whose results vary by device.

| Topic | Sections |
|---|---|
| Program structure | [1. Source and drawing](#1-source-and-drawing) · [2. Migration](#2-migration) · [3. Seats](#3-seats) |
| [4. Values and control](#4-values-and-control) | [Types](#types-and-literals) · [Ranges](#ranges) · [Bindings and calls](#bindings-and-calls) · [Facts](#facts) · [Recursion](#recursive-functions) |
| Generic code | [Type groups](#functions-for-several-types) · [Callbacks](#compile-time-callbacks) · [Function tables](#constant-tables-of-functions) · [Open types](#generic-functions-over-any-value-type) · [JSON](#values-as-json) |
| Expressions | [Match](#match) · [Queries](#queries) · [Operators and loops](#operators-and-loops) · [Built-ins](#built-ins) · [Random draws](#random-draws) |
| Runtime | [5. Node and stub code](#5-node-and-stub-code) · [6. Arrays and references](#6-arrays-and-references) · [Populations](#populations) · [7. Nodes](#7-nodes) |
| Composition | [8. Worlds](#8-worlds) · [Data](#data) · [Scripts](#scripts) · [Ports](#ports) · [9. Interfaces](#9-interfaces) · [10. Exports, enums and flag sets](#10-exports-enums-and-flag-sets) |
| [11. Views](#11-views) | [Access](#access) · [Allocation](#room-from-a-source) · [Failure](#failure) · [Proofs and lifetimes](#proofs-and-lifetimes) |
| Tools and tests | [Formatting](#formatting) · [Documentation](#documentation) · [Identities](#what-is-the-same) · [Workloads](#what-a-function-usually-gets) · [Diagnostics](#diagnostics) |

See [arithmetic](arithmetic.md) for exact numeric results and
[PIR effects](pir.md#4-effects-and-the-verifier) for the restrictions on
what each function can do.

## 1. Source and drawing

Names are case-sensitive and match `[A-Za-z_][A-Za-z_0-9]*`. Built-ins
need no import. A qualified name such as `Lists.push` looks up `push` in
a module or interface named `Lists` among the supplied sources and standard
modules. The import is optional.

A visible declaration, parameter or variable named `Lists` takes precedence
over an implicit module name. An explicit `import Lists` conflicts with
such a name (`N002`). Both imports and qualified uses create dependencies.
Together they must form an acyclic graph (`N013`).

**Token boundaries.** Whitespace separates tokens. A newline before `(`
or `[` starts a new value. Otherwise a line continues the preceding expression
when the grammar allows it. If the preceding line ends with `let y = a`,
write `- x` to subtract `x` or `(-x)` to start a separate expression.
At such a boundary, `-` or `&` immediately followed by its operand, or `.`
followed by a name, is ambiguous and rejected.

**Text and literals.** Source and text use UTF-8. Escape bidirectional control
characters. A `//` comment ends at the next newline. Hexadecimal integers
require lowercase `0x` followed by at least one hexadecimal digit.

- A string gives a byte view `[u8]`. When a raw module expects `ptr`, it
  gives the address of a zero-terminated string.
- Single-line strings support `\n`, `\r`, `\t`, `\0`, `\"`, `\\` and
  Unicode scalar escapes such as `\u{1F41F}`.
- A line ending in `"""` opens a multiline literal. The closing `"""` starts
  a line after zero or more spaces. The compiler removes that many spaces
  from each intervening line and joins the lines with LF. Empty lines
  don't need indentation.
- A single-quoted character is a bare integer (`'0'` is 48). Use one
  printable ASCII character or `\n`, `\r`, `\t`, `\0`, `\'`, `\\`,
  `\u{0}` through `\u{7F}`. The compiler rejects multibyte UTF-8 characters.
  Use a conversion such as `u8('0')` to specify the width.

### Passes

A compute pass runs a kernel once per element. Its results are available to
later stages of the same module instance for the rest of the frame.

```puck
pass scaled: compute(777) {
  kernel(i: element_index) -> u32 { u32(i) * 2 }
}
```

The element count must be a constant from 1 through 4,194,240. The kernel
receives an `i32` index in `0..count`. To read `scaled[n]`, the checker
must be able to prove that `n` is in range. Results are 32- or 64-bit
numbers or vectors. They never enter simulation state.

A vector result occupies one `T` in a function with `where T in any`.
A callback can read `shown` values and earlier results. A call with no
result can end a loop or branch, but the stage must produce its output.

A graphics pass draws triangles. Here, each instance draws three vertices
and passes a different color to the fragment stage.

```puck
pass lamps: graphics(screen, clear = (0, 0, 0, 1)) {
  vertex(i: vertex_index, n: instance_index) -> (position, ink: float32x3) {
    ((corner(i), 0, 1), (float32(n), 0.5, 0))
  }
  fragment(ink: float32x3) -> color0 { (ink, 1) }
  draw 3, instances = 2
}
```

After `screen`, a graphics pass can specify `depth`, a blend mode
(`blend = over` or `blend = add`) and a constant `clear` color. Only the
first graphics pass in a module may set `clear`. Draw opaque passes first,
then blended passes from back to front. See [frame blending](frame.md#4-the-frame-program)
for premultiplied `over` and additive `add`.

**Stage interfaces.** The vertex stage takes `i: vertex_index` and optionally
`n: instance_index`. It returns `position` or a tuple such as
`(position, ink: float32x3, cell: u32)`. Fragment inputs must match the
extra outputs by name, order and type. Floating-point values use
perspective-correct interpolation. Integer values come from the first
vertex. A fragment returns `color0`, exits with `discard` or, when depth
is enabled, returns `(color0, position)` to move its depth farther away.
Both stages can read `screen_size: float32x2` in pixels.

**Snapshot reads.** `shown` accepts fields of local state or an
[owner's exported state](#8-worlds), including member access and indices
proved in bounds. With `let w = shown(walls[n])`, the shader reads each
member where it uses it. Fixed-point lanes become `float32`, Booleans
remain `bool`, and integers and flag sets up to 32 bits become `i32` or
`u32` according to signedness. Constants and table elements use the same
conversions without `shown`. A shader table holds at most 256 elements.

Use `shown(pos - eye)` to subtract matching `fixed64` scalars or vectors
before conversion. This preserves small differences between large
coordinates. Compare occupant IDs with `shown_before` and `shown_now`
to avoid interpolating between different occupants of a reused slot.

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

A migration adapts saved state to a new layout. `puckc check` accepts a
draft. Composition in the same output directory resolves `old` against
the previous plan and layout.

- Rename a field with `level: fixed64 = 0 from height` or remove it with
  `retired total`. See [field lineage](layout.md#5-field-identity-and-lineage).
- Preserve a suspended script under a new name with `script stun() from daze { ... }`.
  Its progress occupies a [separate field](../cases/scripts-that-had-another-name.puck)
  in the state or containing struct.
- To change units, introduce a new field. The [composer](../src/compiler/derivation.puck)
  copies an unchanged instance layout without calling `migrate`, even when
  another instance changed. In the following example, the new field holds
  millilitres and the old field held litres.

```puck
state {
  millilitres: u64 = 0
  retired litres
}
migrate { millilitres = u64(old.litres) * 1000 }
```

Read prior state through `old`, using the old variant names. Assign each
non-array field at most once. Write array elements in place. Even after an
early return, unassigned fields retain [derived values or defaults](layout.md#7-zero-initialization-and-derived-migrations).
If you remove [`migrate`](plan.md#6-migration-programs) while older saves
still need it, those saves can silently receive the derived values instead.

## 3. Seats

Inputs bound to `seat gamepad` share a command type. Use an array-free state
struct that accepts all zeros at rest, or an array of optional records
for several players. See [device mappings](input.md#7-devices-and-players)
and [player transfers](#ports).

## 4. Values and control

### Types and literals

Puck has `bool`, [integers](arithmetic.md#3-integers),
[fixed-point numbers](arithmetic.md#2-fixed-point), structs, enums and
flag sets. Floating-point code also has `float32`. Append `x2`, `x3` or
`x4` to a supported scalar type to specify the number of components
(*lanes*) in a vector. Parentheses group expressions or form vectors.
Brackets form arrays, including the one-element array `[x]`.

Arrays, views, structs and enums can nest up to 64 levels, counting the
innermost number. Statements and expressions can nest up to 100 levels.
A block may have at most 1,000 exits (`R013`).

**Literal types and rounding**

- A suffix (`0.1fixed64`) preserves the exact literal value. A conversion
  (`fixed64(0.1)`) rounds it. Otherwise, the other operand or the
  destination supplies the type across `+`, `-`, `*`, `min`, `max`,
  `clamp`, `if` branches and vector lanes.
- For the minimum signed value, the minus sign belongs to the literal,
  including inside `wrap` and `sat`. For example, `-128i8` fits and
  `128i8` does not.
- Untyped integers default to `i32`. Decimals and vectors need a type, including
  [in each branch](../cases/refused/T039-arm.puck). Shader decimals default to `float32`.
- Arithmetic on untyped numbers is exact. The destination rounds the result
  once. For example, `10 * 0.21` converts to the [`float32` nearest to 2.1](../cases/sums-without-a-type-as-floats.puck).
- Evaluate a bare integer expression before checking whether its result fits.
  Width-dependent `~`, `wrap` and `sat` need a typed operand, as in `wrap(5u8 - 6)`.
- An integer converts implicitly to fixed point when its inferred range fits,
  and to `float32` within ±2²⁴. For larger integers write `float32(...)`.
  Integer quotients require explicit conversion. In fixed-point or floating-point
  contexts, division of bare integers must be exact. `8 / 2` gives 4.
  For 3.5, write `7.0 / 2`.

**Fixed-point products.** In a [fixed-point formula](arithmetic.md#fixed-formulas),
a decimal paired with an integer defaults to `fixed64`. If the context
expects `fixed64`, that expectation reaches every product in the formula.
In those products a literal or integer paired with `unit64` takes `fixed64`.

The context can be a return type, parameter type, store, or explicit
`fixed64(...)` conversion. A `fixed64` operand can also supply the context
in either order in a sum, product, quotient, comparison, `min` or alternative
branch. The expectation propagates through signs, `+ - * /`, `abs`, `sqrt`,
`min`, `max`, `clamp`, `if` and `match`. It also propagates through
[vector lane selection](../cases/lanes-of-formulas.puck) and a sum of lanes.

For `a: fixed64` and `w: unit64`, `a * sqrt(w * 9)` and `sqrt(w * 9) * a`
[have the same value](../cases/expected-products.puck). In a `fixed64`
return context, `sqrt(w * 9)` and `fixed64(sqrt(w * 9))` also agree.
`round`, `floor` and an untyped `let` supply no expected type.
The rule affects products only. In `fixed64(if c then w * 0.5 else -u)`,
the first branch gives `fixed64` and the second [still gives `unit64`](../cases/refused/T001-expected-product.puck).
Write `fixed64(-u)` for the second branch.

**Constants.** An untyped `const` behaves like a parenthesized expression
typed at each use. For example, `const third = 1.0 / 3` stays exact.
A numeric constant has a type only if the declaration supplies one.
Other values retain their types. After `const n = tzcnt(u64(4096))`,
`n` is the number 12 and fits wherever 12 does. Untyped constants permit
the same expressions as typed constants except blocks. For `wrap(n)`,
`sat(n)` or `~n`, declare a type such as `const n: u32 = ...`.

Integer expressions made entirely of constants and bare numbers use exact
arithmetic for `+ - * / % << >> & | ^`, `min`, `max`, `abs` and `clamp`,
even with typed constants. Given `const edge: u32 = 65536`, both `-edge`
and `edge * edge` are valid if the destination can hold the result.
A result that fits the constants' type retains that type. Inside `wrap`
and `sat` the type matters just as it does for variables.

### Ranges

A declared range limits an integer or fixed-point value. You can specify
a range on a state field, member, array element, parameter, result or
local variable. For vectors the range applies to each lane. For example,
each component of `speed: fixed64x3 in -300..=300` must be between −300
and 300 inclusive.

In types, loops and slices, `a..b` excludes `b` and `a..=b` includes
it. A declared range must be nonempty. An omitted endpoint defaults to
the corresponding limit of the lane type. Endpoints are constants with
two exceptions for integer results. The upper bound can be a parameter
of the same type (`-> T in 0..b`) or, for `u64`, the length of a view
(`u64 in 0..length(items)?`).

- Unless the code handles [failure](#failure), the checker must prove
  that writes, arguments and returns satisfy their declared ranges after
  [rounding](arithmetic.md#1-notation) (`R015`) and that integer values
  fit their types (`R001`).
- An unrestricted `fixed64` saturates silently at its type limits. So does
  a `unit64` at a typed binding, assignment (including `+=`), argument,
  member or return.
- An untyped `let` or `var` cannot bind a `unit64` formula that might exceed
  the type limits ([`R001`](../cases/refused/R001-unit64-names.puck)).
  This includes vectors and [individual lanes](../cases/refused/R001-unit64-lanes.puck).
  A binding would round and potentially saturate an intermediate result
  that a larger formula such as `a * (w * 3)` could use in full.
  Choose explicitly. `let s: unit64 = w * 3` and `let s = sat(w * 3)`
  saturate at the type limits. `clamp` can impose tighter limits.
  `let s = fixed64(w) * 3` [preserves the larger value](../cases/unit64-names.puck).
  The same restriction applies to values selected by `min`, `max` and `first` queries.
- A read-only view accepts a narrower element range. Writable views and
  references require identical ranges because a caller can write through
  them. Atomics, `load` and `store` use unrestricted words. Raw and
  foreign code must preserve declared ranges.
- See [fixed point](arithmetic.md#2-fixed-point) for roots and divisors and
  [integers](arithmetic.md#3-integers) for shifts and overflow.

#### How the checker infers ranges

Given `state { lit: u32 in 0..=24 }`, `lit - 1` spans −1 through 23.
A guard proves the write fits.

```puck
tick { if lit >= 1 { lit = lit - 1 } }
```

In a loop, the checker tracks local variables and the tick's own state
fields. It loses track of `own.lit` through the reference `own: &State`.
To retain the bound, count in a local variable and write the field once.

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
| `x * x` | nonnegative for identical [stable expressions](../src/compiler/checker/expressions.puck), including casts of tracked reads, and fixed-point polynomials |
| `a + (b - a) * t` (fixed, `a` name, `t` in `0..=1`) | union of ranges of `a` and `b` |

Other expressions take their type's range.

**Conditions.** A branch or `while` body inherits its condition. After an
early exit the remaining path inherits the opposite facts. When paths
merge, the checker keeps only facts common to both.

Comparisons can narrow a range or exclude zero. For `x != c`, the checker
can remove `c` if it is an endpoint of `x`'s range. Given `a <= b`, the
additional fact `a != b` proves `a < b`. Boolean operators propagate
constraints. A true `all` or a false `any` constrains every lane. A value
below `min(a, b, c)` is [below each operand](../cases/least-of-several.puck).
The analogous rule holds above `max`.

When numeric facts make a branch unreachable, the checker still checks
its types. It [requires no proof](../cases/where-nothing-gets.puck) of
ranges, indices, counts or divisors there, and ignores that branch's
result when combining ranges. A constant or a type can make a branch
unreachable without making the program invalid. The checker still
examines every arm of an enum `match`.

For unsigned operands, `b < a` proves `a - b >= 1`. Comparing a difference
or its absolute value bounds both directions per lane. Linear combinations
retain constant offsets, so `y * 16 + x + 1 < 256` bounds that index.
For nonnegative `n`, comparing `n % k` with constant divisor `k` can narrow
`n`. Facts about an immutable binding propagate to its immutable inputs and to a copied location until a write.

**Writes.** A write invalidates facts about its target. A repeated read of
`v[y * 16 + x]` denotes the same value until a conflicting store, writable
call or index change. Disjoint indices and distinct members keep their facts.
Raw modules cannot assume this because other threads can write.

**Loops.** In `for i in a..b` the counter spans `low(a)..high(b)`.
On entry the checker clears facts about assigned names, except for
accumulators. It recognizes updates such as `n = n + e`, `n = e + n`,
`n = n - e` or `sum.n += e` when `e` doesn't use the accumulator.

If a loop runs at most *N* times and each update changes the value by
at most *s*, the change from the initial value can reach (*N* − 1) × *s*
at the start of an iteration and *N* × *s* at loop exit. Nested iteration
counts multiply. Fixed-point accumulators saturate at each step, so
the bound must also cover a partial sum starting at the last saturation.
An integer that increases by at most one per iteration keeps its bound
relative to the counter. You can use that bound in a final slice.

For other assignments the checker combines the starting range with the
[range of values assigned by an iteration](../cases/limits-set-in-loops.puck).
For example, after `var at: u32 = 0`, repeating `at = (at + 1) % 8` keeps
`at` below 8. A [nonincreasing counter](../cases/counts-that-only-fall.puck)
keeps its initial upper bound, including with `sat(j -= 1)` or with
`wrap(j -= 1)` when the checker can rule out wraparound. A nondecreasing
counter keeps its initial lower bound.

**Polynomials.** Simple interval arithmetic can overestimate a result when
a fixed-point value appears more than once. The checker can treat the
expression as a polynomial and intersect the interval with bounds derived
from its Bernstein coefficients. These coefficients bound the polynomial
over the input ranges.

The [implementation limits](../src/compiler/checker/formulas.puck) are
16 variables, degree 15 per variable and 1,024 coefficients. To count the
coefficients, add one to each variable's degree and multiply the results.
A vector counts as one variable.

The checker expands addition, subtraction, negation, multiplication and
division by constants. Other subexpressions become variables. Identical
pure subexpressions share a variable when they have no calls or branches.
A binding rounds and starts a new calculation. The checker can simplify
up to four `min` or `max` operations with constants if one side always
wins. The rules in this section suffice for acceptance. A checker may
prove more.

### Bindings and calls

Module declarations are visible throughout the module. Names must be
distinct, with one exception. A local or parameter can share a function's
name. Before `(` the name denotes the function. Elsewhere it denotes the
value. Only `fn(...)` parameters and [functions in constants](#constant-tables-of-functions)
can be called as values.

Functions cannot access state fields or inputs by name and may reuse
those names. Ticks, migrations and passes reserve them.

- `let` binds a name once. `var` allows reassignment. Every path must assign
  a value before reading it. `let (s, c) = pair` evaluates `pair` once and
  unpacks lanes or members. Use `_` to skip a component or `let _ = f()`
  to discard an entire result, including a `T?`.
- An untyped integer `let` without `else` can defer overflow for `+ - *` or negation
  on one type. It computes once, but each use chooses exact width or wrapping.
  With unsigned `n`, `let d = n - 9` can still satisfy `d < 0`.
  A typed binding or `else` forces evaluation at the binding.
- Compound assignments evaluate the destination once, read it, then evaluate
  the right side. `+=`, `-=`, `*=`, `/=`, `wrap(x += e)` and `sat(x += e)` are statements.
- Name arguments and struct members in declaration order (`T033`).
  Evaluation follows written order. The [checker](../src/compiler/checker/orders.puck)
  permits some calls out of order when reordering could change the result,
  as in `Part(was = r.names(), key = r.string())`. If the checker refuses the
  call, bind the arguments that must run first.
- Type arguments come first and take no name. `positional fn` and variadic
  foreign functions take unnamed arguments, including blocks. Built-ins are
  positional except `atomic_compare_exchange`, `add_carry`, `sub_borrow`, `cpuid`
  and SHA steps.
- A `positional struct` takes unnamed members in declaration order.
  Trailing members with defaults are optional. When the type is known,
  two or more parenthesized values construct the struct. In raw code
  `Spelling(p)` with one unnamed pointer reads from address `p`. To avoid
  ambiguity, a positional struct needs at least two members or a first
  member whose type differs from `ptr` (`T010`).

  ```puck
  positional struct Spelling { text: [u8] op: Op form: Form gives: Gives = .both }
  const spellings: [Spelling] = [
    ("add", .add, .two),
    ("shl", .shl, .shift, .carry),
    Spelling("not", .not, .one, .nothing)
  ]
  ```
- `x.f(...)` looks up `f` only in the module that declares the struct or
  enum type of `x`. You can omit that module's name and import.
  Private functions remain local (`N010`).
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

A *fact* is a relationship the checker can rely on at a particular
point in the program. A function's `where` clause states preconditions
on its arguments and postconditions on its `result`.

```puck
fn left(bag: u32, taken: u32) -> u32 where taken <= bag { return bag - taken }
fn part(v: [u8], start: u64, count: u64) -> [u8] where start + count <= length(v) {
  return v[start..start + count]
}
fn half(n: u32 in 1..) -> u32 where result < n { return n / 2 }
```

The caller must prove the preconditions (`R020`) or, outside shaders,
handle failure with `else`. The function assumes the preconditions and
must prove the postconditions at every `return`. The caller can rely on
the postconditions after the call. For `T?` they apply only when a value
is present. For example, `-> u32 in 0..n` promises `result < n`.

A fact can mention at most four distinct names, counting a length as one.

Compare linear combinations of integers or fixed-point values up to 64 bits
and view lengths with `< <= == >= >`. Join facts with `and`. Use
`all(least <= greatest)` for vectors. The checker rejects unsatisfiable
clauses (`T047`). Facts belong to the signature, after any type constraints
in a separate `where`. External, foreign and question entries exclude them.

A struct's `where` follows `}`. Defaults (including zero in `stack`),
constructors and member writes must preserve it (`R021`). For `where low <= high`,
update coupled members together with `s = Span(low = a, high = b)`.
Seats, ports, questions and answers check facts on arrival. Tightening
a state struct's facts requires `migrate` in player plans (`LAY08`).
Local play resets failing members to defaults.

A `where` clause on `state` expresses an invariant across fields.
In the following example a transfer between accounts must preserve
the total balance.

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

Defaults must satisfy state facts. The checker assumes them on entry
to `begin`, `tick` and `&State` functions and after `&State` calls.
It requires proof before passing `&State`, at every exit and on leaving
`migrate` (`R021`). In `lock`, the two assignments can temporarily change
the total because the function restores it before returning.

Exact integer updates shift known sums. `sat`, `wrap`, fixed-point writes
and loops writing a referenced field drop the fact. Both branches must
preserve it. Scripts update these fields through `&State` functions.
Raw modules forbid state facts (`T047`).

### Recursive functions

Declare the depth of direct or mutual recursion in the function header.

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

- `depth N` limits the number of calls active at once, including the
  initial call. `N` ranges from 1 through 65,536. `bound N` limits the
  total number of calls per top-level invocation. If you write only
  `bound`, it sets `depth` to the same value.
- A depth formula adds parameters and constants. It must always be at
  least 1, and its constant terms must sum to a value that fits `i256`.
  The checker proves a strict decrease at each recursive call (`E004`),
  eliminating the runtime depth counter. In `best`, every recursive call
  reduces `left` by one. You may omit `bound` if the depth implies at
  most 2³² − 1 calls (`E017`).
- A call beyond its limit takes the `else` of that call or faults with the cycle name.
- Every cycle must pass through a `depth` declaration. Functions with
  numeric limits in the same cycle share a counter and must agree on
  those limits. Recursive calls can pass references, views, `&State`,
  open types and existing block parameters. They cannot create new blocks.
  Scripts and shaders cannot recurse (`E003`). SPIR-V forbids recursion.

The checker proves the depth for [every version](../cases/recursive-versions.puck),
even one that no caller chooses. To [pass a block on](../cases/recursive-block.puck),
write `each(n = n - 1, f = f)`. Each call of `f` sees the writes of the previous
call, including those made deeper in the recursion.

### Functions that give memory back

An `ends` clause describes which memory a function releases. It follows
`depth` and `bound` and precedes `where` in the function header.

```puck
export fn close(of: &Arena) ends of { }
export fn reset(of: &Arena, to: u64) ends of since to { }
export fn reset(of: &Reserve) ends of.source { }
```

- `ends of` invalidates allocations from the sources in `of` and memory
  referenced by its views on return. When the parameter contains neither,
  as with a pool's own view, the clause applies to the parameter itself.
- `ends of.source` selects one member. You can repeat `ends` for multiple
  parameters or members.
- `since to` preserves allocations made before the call that produced
  `to`, as in `let mark = arena.mark()`. A constant invalidates all of them.

Declare `ends` on the function that releases the memory. The checker
propagates this effect through callers. Using a [view of released memory](#proofs-and-lifetimes)
is an error (`E019`).

### Functions for several types

A generic function can work with a group of related types. Its `where`
clause selects the group. The checker validates the definition for
the permitted types.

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
| `any` | [every value type](#generic-functions-over-any-value-type) |
| `zeroed` | `any` types whose all-zero bytes are valid ([`room`](#room-from-a-source)) |
| `data` | types that have a [form in JSON](#values-as-json), in Json and JsonRooms alone |

- `fractional`/`number` drop `float32` if a `T` parameter declares a range. Groups drop `u256`/`i256` when the function uses vectors of `T`.
- Arguments determine `T` and must agree (`T001`). The expected result comes
  next, then literals. Decimals exclude integers. Bare numbers prefer
  `fixed64` to `unit64`. An ordinary call with only bare numbers needs a
  result type. Ticks, `begin`, migrations, scripts, examples, constants and properties exclude
  `float32`. A numeric property covers each remaining type.

`bits(T)` gives a bare integer usable in ranges. `least(T)` and `greatest(T)`
give the bounds. Integer bounds act as literals and supply width for `~`,
`wrap` and `sat`. `unsigned(T)` and `signed(T)` preserve width. `wide(T)`
doubles it. `unit(T)` maps fixed point to `unit64` and preserves `float32`.

**Lanes.** Use `N in 1..=4` to cover both scalars (`N = 1`) and vectors
(`N = 2`, `3` or `4`). Types can use the lane count in forms such as
`TxN`, `fixed64xN` and `unit(T)xN`.

```puck
fn mix(a: TxN, b: TxN, t: T) -> TxN where T in fractional, N in 1..=4 {
  let f = clamp(t, 0, 1)
  return a * (1 - f) + b * f
}
```

The arguments and expected result determine `N`. All arguments must agree.
Inside the function, `N` is a bare integer.
A struct can take just a lane parameter, as in `Box(3)`.
Shader overloads may have their own lanes (`fn unit(v: float32xN) -> float32xN? where N in 2..=4`).
Only modules whose [bodies travel](plan.md#1-products-and-their-keys) may export generic functions.

### Compile-time callbacks

A parameter of type `fn(...)` is a compile-time callback. The caller
provides a block of code for the function to invoke.

```puck
fn each(count: u32 in 0..=9, do: fn(i: u32 in 0..9)) { for i in 0..count { do(i = i) } }

fn total(count: u32 in 0..=9) -> u32 {
  var sum: u32 = 0
  each(count = count, do = (i) { sum = wrap(sum + i) })
  return sum
}
```

Supply a block such as `(i) { ... }`, another callback parameter, or
a compatible function. In a block, `_` skips a parameter. A function
must accept every value in the specified parameter ranges and return
a value within the declared result range. You can pass a [generic function
by name](../cases/instances.puck). The checker must prove its required
facts (`T046`).

Blocks can run repeatedly or never, in any order. Check limits inside.
If a block writes a captured variable, the call must stand alone (`T036`).
Afterwards the checker uses the variable's declared range.
In `begin`, `tick` or a `script`, a call that passes both `&state` and a block
is also refused (`T036`), [even if the block never uses state](../cases/missing/state-and-block.puck).
Read structs with arrays in place and pass indices for views.

Each final path supplies a value. Blocks exclude `return`, `break` and
`continue` (`T044`). Callbacks cannot be stored or returned (`T045`).
Calls specialize even in shaders and across modules whose
[bodies travel](plan.md#1-products-and-their-keys). Raw exports exclude callbacks.

#### Optional callbacks

Add `= none` after a callback type to make the argument optional.
Use `if let` to bind the callback when supplied.

```puck
export fn is_before(a: T, b: T, less: fn(a: T, b: T) -> bool = none) -> bool where T in any {
  if let rule = less { return rule(a = a, b = b) } else { return rank(a) < rank(b) }
}

is_before(a = 1u32, b = 2u32)                               // by their own order
is_before(a = one, b = other, less = (a, b) { a.at < b.at })
```

- The compiler selects a version of the function at each call. Each
  version contains only its branch of the `if`, so there is no runtime
  presence check. A type requirement in one branch applies only to calls
  that use it. The first call above needs a [`rank`](#built-ins) for `T`
  (`T011`). The second supplies a comparison and needs no rank.
- The callback name is unavailable outside `if let` (`N001`). To forward
  a callback, pass the name bound by `if let`.
- A function may have only one optional parameter. Every other argument
  is required. An explicit type list such as `where T in u32, u64`
  cannot accompany an optional callback (`T033`).

### Constant tables of functions

A constant table can store function names directly or in struct members.
At runtime an index selects the function to call. Here, `m.pose` selects
both an action and the transition to the next pose.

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

**Storage.** Each entry names a function known at compile time. No state,
variable, parameter, result, payload or open type can hold the function or
a struct containing it (`T045`). Keep the index in state. Saves, replays
and migrations therefore contain no function addresses.

An untyped `let` or a `for` loop over the table can bind an entry. You can
call the function and read the other members of its row. To supply a
callback, pass a block such as `(n) { steps[at](n = n) }`.

**Call contract.** Name arguments as declared in the function type.
Every entry must accept the full parameter ranges, use the declared
parameter names and return within the declared result range (`T046`).
It cannot require stronger `where` facts. Callers need to prove only
the type's preconditions and can assume only its postconditions. The type
selects a version of a generic function. If an entry should do nothing,
supply a function with an empty body. There is no `none` entry.

Prove the index in range or handle failure with `else`. For an
[enum-indexed table](#built-ins) such as
`const moves: [fn(x: i32) -> i32; Kind] = [idle = stay, hunt = nearer]`,
a variant always identifies an entry. The call `moves[kind](x = x)`
requires no bounds check.

**Effects.** The checker accounts for every possible target when deciding
whether a simulation or shader can call the table, which [memory is
released](#functions-that-give-memory-back) and which views can be retained.
A function that recurses through the table must [declare a depth](#recursive-functions).
For formulas over the same parameters, the call uses the greatest depth.
One past a depth that is counted ends the program, also before
an `else`.

**Visibility.** An exported table can include private functions. If they
take `&State`, export a function that calls the table instead. A table
cannot include an entry from another module's table.

**Implementation.** Dispatch resembles a [`match`](#match). Each branch
calls a known function, allowing the compiler to inline short functions.
This also works in shaders. If many entries share a few functions, a byte
table first identifies the function.

### Generic functions over any value type

Use `where T in any` when a function can work with any value type.
The body must work without knowing its members, order or size (`T049`).

```puck
export fn partition_point(items: [T], before: fn(it: T) -> bool) -> u64 where T in any {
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

- A function can move, store, return or pass `T` and use `==`, `!=`,
  [`hash` or `rank`](#built-ins) where supported. Supply a callback for
  other orderings or field access, and a writable view such as `room: &[T]`
  for storage.
- `T` covers numbers, vectors, `bool`, enums, member IDs, views and structs
  of these. Structs containing arrays are excluded (`T011`).
- A function that only moves values can accept views and structs containing
  them, as in `Lists.List([u8])`. Comparing or hashing such a `T` would
  compare addresses, so the checker rejects it (`T011`), even through a
  callee. A use of `rank` similarly restricts callers to types with a rank.
  Stored views must outlive the [storage](#proofs-and-lifetimes).
- Infer `T` from container elements, then values, then the expected result.
  Bare numbers supply no type. A result-only `T` needs a typed destination
  such as `let x: &[Part] = w.zeros(n)` (`T041`).
- `where T in zeroed` restricts `T` to types for which all-zero bytes
  form a valid value. This lets the function use [`room`](#room-from-a-source).
  With `any`, neither allocating `T` with `room` nor passing it to a
  function that requires `zeroed` is valid (`T011`, `T049`).
- In `any` and `zeroed` functions, only results can have type `T?`.
  A struct can hold a `T?` member, but generic code can't read it.
- Multiple open parameters such as `where K in any, V in any` resolve
  independently. Only [facts](#facts) can accompany them. The checker
  checks the body once. A property uses `T = u32`. Equal
  [memory shapes](../src/compiler/closed.puck) share one version, even
  in shaders.
- A generic struct such as `export struct Queue { items: [T; 32] ... } where T in any`
  can supply an ordinary type such as `Queue(Order)` for state, saves and
  exports. Raw modules cannot export open-type functions.

### Values as JSON

[Json](../src/std/text/json.puck) uses the Puck type to determine how
to read and write each supported value. For example, the following
declaration supplies the field names, price range and default for `is_new`.

```puck
struct Item { id: u32 name: [u8] price: fixed64 in 0..=1000 is_new: bool = false as "is-new" }
```

```puck
let r = stack(Json.Reader(text = text))
if not r.read(&item) { return r.message(&line) }   // 1:20: /price: `price` takes a number in 0..=1000, and this is -1
let is_written = w.write(item)
```

- `Json.read`, `read_next`, `write` and `write_canonical` and
  `JsonRooms.read_in`, `read_next_in`, `text_of` and `canonical_of`
  declare an open `data` type and have no body. For each requested type
  the compiler generates a Puck function and checks it with the requesting
  module. Only these modules may use `data` (`T040`). A body with an open
  type cannot call these functions.
- A trailing `as "text"` specifies the JSON name of a member or variant.
  `enum Event as "kind" { ... }` stores the variant name in the object's
  `kind` member.
- If any part of a type lacks a JSON representation, the checker rejects
  the request (`T011`). A module can define a custom representation with
  `read_json` and `write_json`. See [JSON types](json.md#types).

**Constants from files.** Only a constant can use `file("page.txt")` to
include a file's text. The path starts in the source file's directory
and can descend into subdirectories. `Json.constant` reads a value from
a file or a quoted string.

```puck
export const page: [u8] = file("page.txt")
const levels: [Level] = Json.constant(file("levels.json"))
```

The compiler reads the file while checking the module and includes it
among the module's build inputs. Changing the file triggers a rebuild.
If the content is invalid, the diagnostic at the constant reports the
file's line and column (`T001`). A missing file gives `N004`.

### Match

A `match` evaluates its input once and runs exactly one arm. For an
[enum](#10-exports-enums-and-flag-sets), each arm names one or more
variants. For an integer, arms can specify numbers, constants and ranges.
Range endpoints follow the same rules as in loops and type declarations.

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

- Arms must cover the [inferred range](#how-the-checker-infers-ranges)
  of the input (`A010`) without overlap (`A014`). For example, if `op`
  is a `u8`, `op >> 6` needs coverage only for 0 through 3.
- Every numeric arm must be reachable (`A015`). Inside an arm, the checker
  narrows the input to the smallest interval covering the matching values.
  In the second arm above, `op - 0x40` therefore needs no check.
- Constant expressions such as `least(i32)..=-1` and `greatest(u8)`
  are valid. Parenthesize `(greatest(T))` because a name followed by
  a single name in parentheses would parse as a variant with a payload
  (`T039`).
- An optional `else` must come last and cover at least one remaining
  variant or number (`A012`). Omit `else` if adding a variant should
  trigger a missing-arm diagnostic. [`puckc ask`](../src/puckc/README.md#what-a-program-uses)
  on an enum or variant lists the `else` arms that cover it.
- Text, `bool` and fixed-point values cannot be matched (`T030`).

**Implementation.** Reordering non-default arms does not affect the
result. Numeric dispatch takes roughly log₂(*n*) comparisons for *n*
contiguous ranges. With up to 16 enum variants the compiler tests them
in arm order.

### A match as a value

A `match` expression yields the last expression of the selected arm.
Like `if ... then ... else`, it can supply an [operand, argument, condition
or member](../cases/match-in-an-expression.puck). The destination supplies
the expected type. Without an expected type, integer branches use the
widest typed branch. A bare number must fit that type or the checker
[rejects it](../cases/refused/T002-ways-without-a-place.puck) (`T002`).
For other values, the first typed arm determines the type. Constants and
numeric expressions in types exclude `match` (`E002`).

An arm may end with [another `match` or an `if` with `else`](../cases/matches-in-arms.puck).
The same rules apply recursively. An arm may also contain statements
before the final value. Their restrictions depend on where the `match` appears.

| Position | Rules for statements in an arm |
|---|---|
| Inside a larger expression | They run before the rest of the expression. Only names and numbers can precede the `match`. No `and`, `or`, `if` or other condition can control whether it runs. The statements cannot change a variable or transfer control (`T022`). |
| Entire value of a statement, optionally followed by `else` | The arm can modify variables or exit with `return`, `break` or `continue` in place of a value. A fixed-point result rounds at the arm. |

A surrounding [`else`](#failure) covers the final value of each arm.
Earlier statements need their own proofs or failure handling.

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

A query reduces a loop to a value. It can iterate over a range, array,
view or population, subject to the restrictions below. A `where` clause
selects items. Its facts hold inside the block, which provides a value
for each selected item. Without a block, a query that needs an item
value uses the loop item itself. For example, `sum(for i in 0..8)` gives 28.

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

| Query | Result | Requirements |
|---|---|---|
| `count` | Number of selected items as `u32`, up to the maximum iteration count | No block (`T018`) |
| `sum` | Sum of the selected values | The maximum possible total must fit the element type (`R001`) |
| `any`, `all` | Whether any or all selected items satisfy the test. On empty input `any` is false and `all` is true. | `all` requires a block |
| `min`, `max` | Smallest or largest value as `T?`, or `none` if empty | Use [optional handling](#failure) to extract a value |
| `first` | First selected value as `T?`, or `none` | Requires `where` (`T018`) |
| `first_position` | First selected position as `u32?` or the destination integer type, or `none` | Array or view only. Requires `where` and forbids a block (`T018`). |
| `positions` | A mask with the first iteration in the least significant bit | Requires `where` and no block (`T018`). Exactly 8, 16, 32 or 64 iterations produce `u8`, `u16`, `u32` or `u64` respectively. See [blocks](#blocks). |

`first` and `first_position` stop as soon as an item matches. The optional
block of `first` runs only for that item. Its final expression is the
result, so put the test in `where`. The result itself cannot be optional
(`T032`) or require storage in place (`T011`). For a population member
with arrays, return its ID with `first(for (id, b) in boats where b.moored { id })`.

A position is relative to the collection in the loop. In `keys[10..]`,
the element `keys[10]` has position 0. The checker retains the bounds
of a position or a counter selected by `first(for i in 0..length(keys) where ...)`.
This lets you index the same collection without another check or return
the position from a function promising `where result < length(keys)`.

Constants and shaders exclude queries (`E002`).

### Operators and loops

Operators have the following precedence, from lowest to highest.

`or` · `and` · `not` · comparisons (`== != < <= > >=`) · `|` · `^` · `&` ·
`<< >>` · `+ -` · `* / %` · unary `- ~`

Comparisons don't chain. Use parentheses around `and` inside `or` and to
group mixed bitwise and arithmetic operators. The operators `and` and
`or` short-circuit. They skip the right operand if the left already
determines the result. Likewise, `if c then a else b` evaluates only
the selected branch.

**Exact width.** In comparisons, indices, slice ends, before `else` and
when filling a destination, scalar integer expressions evaluate exactly
through `+ - * / % & >>`, negation, `sum`, `min`, `max`, `clamp`, `abs`, `if` and `match`.
The limit is 128 bits, or 256 with a [256-bit](#integers-of-256-bits)
operand or destination. Comparisons and `else` bounds can use up to
512 bits for sums, differences and products, even across signedness (`R001` beyond).
Shaders accept single integers proved to fit but lack exact intermediates.

A *place* is a destination such as a result, argument, member, assignment
target, binding, constant element, typed vector lane or typed loop bound.
Only the final value must fit the place. For example, when `heat` is
a `u8`, `heat = max(heat - 180, 0)` is valid even if the subtraction
produces a negative number. If the final value may exceed the range,
handle failure with `else` (`R001`). A call has its declared result type.

An untyped binding takes the operand type. Mixed operands, branches,
`min`, `max` and `clamp` use a wider enclosing type when available.
Incompatible types such as `u32` and `i32` need conversion (`T001`).
A shift count can have any integer type, even for vectors. Its type does
not affect the result width. When shifting a bare number by a variable
count, the destination or another operand supplies the type. With neither,
as in `let bit = 1 << n`, the number defaults to `i32`.

`sat` limits the result of one operation to the type bounds. Its operands
must fit. It accepts `+`, `-`, `*`, `sum`, negation, `abs`, conversions,
`round` and `floor`. For `unit64` it also accepts a
quotient and a `sqrt`. A `fixed64` has no `sat` (`T019`). Around a formula of `unit64` it rounds that and stops at the
ends of the type before the rest goes on: `a * sat(w * 3)` is at most twice `a`.
A `unit64` division by a variable or a square root rounds within the
formula. If the result could fall outside [−2, 2), the checker
[rejects the expression](../cases/refused/R007-unit64.puck) (`R007`).
An `else` handles division by zero. It cannot handle a nonzero divisor
so small that the quotient exceeds the range.

For example, if `w = 1` and `u = 0.25`, the quotient is 4. In
[`sat(w / u)`](../cases/unit64-ends.puck), the `unit64` result saturates
one step below 2, even inside an expression expecting `fixed64`.
Converting both operands first, as in `fixed64(w) / fixed64(u)`, gives 4.

`wrap` truncates a scalar integer result to the destination width or the
widest operand. Inner arithmetic stays exact until another wrap or
conversion. In `wrap(wrap(a + b) / 2)` the sum truncates before division.
Integer vectors and shaders wrap each operation. See [fixed formulas](arithmetic.md#fixed-formulas)
for `wrap` on `unit64`. Only `add` and `sub` take a wrapping mode on
`unit64` in [PIR](pir.md).

Constants follow the same rules even when a sum, difference or product
exceeds 256 bits. For example, with `const m: u128 = greatest(u128)`,
`wrap(m * m)` gives 1 and `sat(m * m)` gives `m`.

`sat`, `~`, `<<` and a nested `wrap` use the operand width, even through
an untyped binding. A left shift by a variable count keeps the low bits
of that width. Implicit widening requires proof that the result fits or
agrees with the wider computation (`T050`). To multiply at the wider
width, widen an operand, as in `wrap(u64(a) * b) / c`. To widen the result
after wrapping, use `u64(wrap(a * b))`.

For the high half of a product of two `u64` or two `u128` values, use
`mul_wide(a, b) >> 64` or `mul_wide(a, b) >> 128` respectively.

`for i in a..b` counts up in the endpoint type, defaulting to `u32`
or `i32` for negative endpoints. `for d in depths` reads array, view or
constant table elements in order, including rows with text and tuples.
Use an index to write, obtain the position or visit structs with arrays (`T048`).

A counted loop needs `bound N` if it could exceed 2³² − 1 iterations.
A `while` loop needs a bound unless its [script](#scripts) waits on every
path or node code specifies `unbounded`. The largest bound is 2³² − 1.

A loop can complete exactly `N` iterations and exit normally. Attempting
one more iteration causes a fault or enters the bound's `else` block,
as in `bound 64 else { return none }`. The preceding iterations have
already run.

#### Blocks

A *block* here means a view of 8, 16, 32 or 64 integers, such as
`text[at..][0..32]`. The source fixes its length so the same program
processes the same number of elements on different processors.
The following example filters spaces and other whitespace from a block.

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

- `positions(for b in block where c)` returns a bit mask. As with
  [BitSets](../src/std/collections/bitsets.puck), `tzcnt` gives the first
  selected position for a nonempty mask, `popcount` counts selected
  elements and `bits & (bits - 1)` clears the lowest set bit.
- `look_up(table, k)` selects byte `k` from a `[u8; 16]` table (`T018`).
  Prove `k` is in `0..=15` (`R005`), even before an `else`. For `b: u8`,
  both `b & 15` and `b >> 4` work. Processors differ on out-of-range
  indices. A constant table lookup over a block processes 32 bytes at once.
- `pack(to, from, chosen)` copies the selected elements of `from` to
  the front of `to` in their original order, fills the remaining elements
  with zeros and returns the selected count as `u32`. The views must
  have equal lengths and the same unrestricted integer element type of
  at most 64 bits (`T018`). The mask has one bit per element. The operation
  reads all of `from` before writing, so the views can overlap.

An ordinary loop can also process a block, as in
`for i in 0..32 { out[i] = classes[block[i] >> 4] }`. The compiler
runs whole blocks of [independent iterations](../src/compiler/apart.puck)
in [lanes](pir.md#310-byte-loops). [Examples](../cases/block-loops.puck)
include reading `text[i - 1]` alongside `text[i]`, saturating sums with
`sat` and combining adjacent digits with `d[2 * i] * 10 + d[2 * i + 1]`.

#### Integers of 256 bits

`u256` and `i256` require an explicit type such as `let n: u256 = a * b`.
These types cannot be used as vector elements, shader types, loop counters,
enum backing types or operands in `where` facts. Constants and ranges can
use all 256 bits, as in `x: u256 in 1 << 255..`.
The checker represents [range endpoints](../src/compiler/edges.puck)
exactly up to 2²⁶². That suffices for the sum, difference or doubling
of 256-bit numbers. Values beyond that limit exceed every integer type.

### Built-ins

Type names convert values. A vector type given one scalar broadcasts it
once (`fixed64x3(r)`, `u32xN(seed)`). Calls never broadcast implicitly.
See [arithmetic](arithmetic.md) for numeric results, including
[`unit_vector`](arithmetic.md#vectors) and [wide products](arithmetic.md#3-integers).

`add_carry` and `sub_borrow` take `a`, `b` and a boolean `carry` or `borrow`.

`hash(x)` returns a deterministic `u64` for [open types](#generic-functions-over-any-value-type)
without views. It ignores struct padding. `hash(x, seed)` overrides the
zero seed with any `u64`. For bytes use [MulCrc.hash](../src/std/hashing/mul_crc.puck).
The compiler needs that module among its inputs (`N004`) even though `hash` needs no import.
Shaders cannot hash (`E003`).

`rank(x)` returns a `u64` with the order of the type of `x`: `a < b` exactly when `rank(a) < rank(b)`. It takes integers of
up to 64 bits, `fixed64`, `unit64`, `bool`, enums without payload, by their numbers, and open types. The least value of
a signed type has rank 0. Wider integers, floats, flags, structs and views have no
built-in rank (`T011`). Supply a comparison rule with an
[optional callback](#optional-callbacks). Shaders cannot use `rank` (`E003`).

For a hash table with 2^k slots, use the highest k bits of `hash`.
Only the high 32 bits are mixed. Always compare the keys themselves.
Limit the number of keys that an untrusted caller can supply, even with
a secret seed. Hash results can change with the standard library.
For a persistent digest use `Xxh128`, or `Sha256` if a collision could
benefit an attacker.

`clamp(x)` uses the destination's inclusive lane bounds or the type limits.
For parameter or view-length bounds, prove the range nonempty.

For scalars, `sum(e)`, `all(e)` and `any(e)` reduce to `(e)` before typing,
bounds checks and rounding. Module declarations can shadow them.

`v[k]` reads a lane. Prove the index in range (`R005`) or supply `else`.
Write by name (`v.x = 3`, `N011`). Equality compares all lanes or members
and can broadcast scalars (`v != 0`). A view in a struct value compares
by length and contents, as on its own. Ordered vector comparisons need
`all(a <= b)` or `any(a <= b)`.

Constant tables accept nested lists, fixed-length byte strings and
comprehensions. In a typed constant a block yields the last expression
on each path. Untyped constants refuse blocks (`T022`).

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

- `cave[y][x]` selects an element, even in a shader. `cave[y]` gives a row view.
- Tables infer length, so `length(rails)` is constant for `const rails: [Rail] = [...]`.
  Private tables can infer element type too.
- An enum in place of the length defines one entry per variant.
  For example, `const prices: [u32; Item] = [soup = 3, bread = 5]`
  associates prices with names. Each variant must occur exactly once
  (`T016`, `N002`). The list can use any order, which `puckc format`
  preserves. Reordering the enum leaves the associations unchanged.
  Unnamed entries give `T033`. `puckc check --fix` supplies names in
  numeric order. The enum must have no payloads and consecutive numbers
  starting at zero. A variant such as `prices[item]` always selects an
  entry. An integer index is an error (`T001`).
- A table of numbers or payload-free enums can supply a view.
  [A table of structs](../cases/refused/T011-table-of-structs.puck)
  cannot (`T011`). The compiler stores each member in a separate column,
  so an entire row has no single address. Iterate with `for`, read
  `rails[i]` or pass a block that reads it.
- Text constants and table fields such as `text: [u8]` give views.
  `keywords[i].text == w` compares lengths and bytes. Both views need the
  same element type without padding, floats or nested views (`T011`).
  Unequal fixed lengths give `R011`. For a variable length or more than
  [32 bytes](../src/compiler/checker/alike.puck), comparison needs
  `Views.equal` from std even without an import.
- A constant row can hold a list of numbers or payload-free enums.
  In `Recipe(name = "bread", needs = [.flour, .water])`, `needs: [Item]`
  can differ in length across rows. Such a list can be [another
  constant](../cases/rows-of-each-number.puck), as in `const all: [[i8]; 2] = [a, b]`.
- Constants can call local simulation functions and imports with
  [traveling bodies](plan.md#1-products-and-their-keys), passing tables as
  views or blocks. The [limit](../src/compiler/checker/workings.puck) is 4,194,304 steps per call.

**Shader functions.** The following functions operate on each lane.
`sqrt` gives 0 for negative inputs. `pow(x, y)` requires `x >= 0`.
Other functions include `fract`, `smoothstep(from, to, x)`, `exp`,
`sin_turns`, `cos_turns` and `angle_turns`. Angles use turns and rounding
depends on the device. `sat(floor(x))` and `sat(round(x))` return `i32`
or `u32`.

Declare a floating-point overload immediately after its fixed-point
function. Keep the names identical and replace fixed-point types
with `float32`.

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
block parameters as counters and ignoring conditions. Indices `4 * i + k`
with `k in 0..4` share a Philox block, as do four aligned sequential draws. In examples and properties,
`begin` uses tick 1 and successive ticks start at 1.

## 5. Node and stub code

A `raw module` can use pointers and declare foreign interfaces. Operations
requiring a raw module include implicit conversions to `ptr` from references
or `Host`, pointer arithmetic, dereferencing, `address`, `cell`,
`view_from_pointer`, `foreign` and `platform`. A node entry must list
all transitive raw modules and platform implementations in `takes`.
Worlds cannot use raw modules.

### Memory and processors

- `ptr` converts to and from `u64`. `null` is zero. `p + n` and `p - n`
  move by `n` bytes, where `n` can have any integer type.
- `stack(64)` allocates a zeroed 64-byte buffer. Each buffer can occupy
  at most 1 MiB, with up to 64 buffers per function (`R013`). The size
  of the entire x86-64 stack frame in bytes must fit a signed 32-bit integer.
- `Seat(p)` views a struct at `p`. `address(w.name)` gives a member's
  address. `size(Seat)` returns the [size in bytes](layout.md#2-sizes-and-alignment).
  The declaration `cell context` creates a [data cell](abi.md#7-the-data-import-cell)
  at `address(context)`.
- `atomic_exchange(u64, p, x)`, `atomic_add(u32, p, x)` and
  `atomic_compare_exchange(u64, at = p, expected = e, value = x)` follow
  [PIR atomic semantics](pir.md#34-words-that-threads-share). The target
  must be naturally aligned. Each operation returns the old value.
- A `u32x4` load or store transfers 16 little-endian bytes and permits
  unaligned addresses. Operators and `bswap` work lane by lane.
- On the CPU, `u64x4` supports loads, stores, `+`, `^`, `&`, `|`, `~`,
  constant shifts, `clamp`, broadcast (`u64x4(n)`), lane permutations
  (`(v.y, v.x, v.w, v.z)`) and individual lane casts. Multiplication
  requires proof that both inputs are below 2³² in every lane.
  Calls using `u64x4` must inline.

`keep_stores(p)` makes preceding writes to memory reachable from `p`
observable to the optimizer, as if the program had read that memory.
For example, the compiler could otherwise omit a final write of zeros to
a private buffer that no code reads afterward. [Secrets](../src/std/net/secrets.puck)
uses this operation when clearing buffers. It emits no instruction and
gives the function the `node` effect.

`pause()` lets a little time pass and leaves its core to the thread beside it: call it in a loop that waits for another thread. It makes the function `node`.

Guard `cpuid`, `xcr0` and SHA operations with [feature checks](pir.md#36-steps-not-every-processor-has).
Check the [HostTable](abi.md#5-the-hosttable-v1) before making host calls.
`const gamepad: [u8; 32] = layout(Gamepads.Gamepad)` records the hash of
a seat's layout.

### Foreign calls

The process `entry` receives the address of the process environment block
(PEB) on Windows or the address of `argc` on Linux. It returns the exit code.

A `foreign win64` or `foreign sysv` block naming a library declares imports.
Use `as "symbol"` for an external name, `version "GLIBC_2.34"` for a symbol
version and a trailing `...` for variadic scalar, Boolean or pointer arguments.
Only programs, platform implementations and library importers may declare
fixed conventions or call `host.sym`.

For an indirect call without a library, pass the target address first as
`at = p`. The name `at` is reserved. `foreign c` selects the platform C
calling convention. `foreign puck` selects the convention for mapped
exports. `address(f)` gives the local function address or the address of
an inbound thunk, the adapter between calling conventions. Scalar types
must match exactly. See [foreign thunks](abi.md#2-foreign-thunks).

## 6. Arrays and references

A state array `[T; N]` can contain structs or other arrays. For example,
`[[u8; wide]; tall]` is a rectangular map with `tall` rows of `wide` bytes,
indexed as `map[y][x]`. Arrays and structs that contain them occupy
storage in place.

**Initialization**

- Members use explicit defaults or zero where valid. A constructor may
  omit defaulted members. State can omit initialized fields. `stack(T)`
  uses defaults, whereas [`room`](#room-from-a-source) supplies zero bytes.
- A view member accepts only an empty default, such as `bare: [u8] = ""`
  or `was: [[u8]] = []`. Other defaults lack storage (`A004`).
- For array-free element types, use a table literal with exactly `N`
  elements, a constant table name, or one number repeated across the
  array (`stock: [u8; 3] = 5`). A row of `u8` also accepts a string
  of exactly the required byte length.

**Copying and resetting**

- Assignment copies arrays, fixed-length views and structs with arrays.
  Embedded views prevent copying. Even if two views overlap, the result
  uses the source contents from before the first write. Only
  [`migrate`](#2-migration) can copy populations together with their IDs.
  Equality also excludes floats, vectors, addresses and padding.
- `camps[i] = Camp(gold = 9)` evaluates the right side first and resets
  the struct in place. This stops its scripts and invalidates its
  population IDs. A single value can fill an array, as in `grid = 0`.
- `own = State()` resets the entire state without calling `begin` again.
  In `tick`, `begin` or a script, write `state = State(...)`. A reset
  empties populations and stops scripts. A script that resets itself
  stops at its next `wait`.

**Passing arguments**

- A parameter `w: World` or `w: &World` passes a struct containing arrays
  by address without copying. This also applies to blocks. A tick can
  pass a state struct by reference only when the struct contains an
  array or lives in one (`&cars[i]`). Raw-module references require
  the `node` effect.
- Across modules, use `&Seat` for exported structs and `ptr` for private
  ones, including `&State`. See [worlds](#8-worlds) and [lifetimes](#proofs-and-lifetimes).

### Populations

A population is a fixed-capacity collection of live members. The declaration
`flock: [Sheep; ..=200]` creates an empty population with room for 200 sheep.
Each addition returns an ID you can keep after the current tick.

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
- IDs default to `none`. Only `add` and iteration produce member IDs.
  `id.slot` is below capacity. [Slot reuse](layout.md#3-pools-handles-generations)
  cannot revive a removed member's ID.
- In passes, `if let s = shown(flock[n])` interpolates only the same live member.
- Loops visit members that were live at entry, in slot order. They skip
  new additions and members removed before their turn. Removal invalidates
  all member references for that population (`E014`).
- Members can have [scripts](#scripts) and arrays. Access a member with
  arrays by reference. Removal or a call through an owner input invalidates
  that reference. A member can hold a population one level deep. The inner
  members cannot have scripts (`T048`).
- A state struct can contain a population. Use `Camp.army.Id` for its ID type
  and `of: &Camp.army` for a writable parameter. The containing struct cannot
  be copied as a whole. Reset it with `camps[i] = Camp()`. Its population
  members can have scripts.
- A local population such as `var units: [Unit; ..=8]` uses stack storage,
  has a private ID type and cannot have scripts (`T048`).
- Functions accept populations by field name (`of: flock` or `of: &flock`).
  Callbacks cannot add or remove members in populations passed to them (`T036`).
- Capacity is at most 131,072. Members cannot contain views. Cross-world
  questions zero world-local IDs such as `Pond.fish.Id`.
- See [pool migration](layout.md#3-pools-handles-generations) for resizing.
  `migrate` permits `add`, `remove`, `&flock[id]` and whole-population moves
  such as `camp.army = old.army`.

## 7. Nodes

A node hosts and schedules worlds on a particular system. Its declaration
selects an `os` ([`windows`](../src/os/win/node.puck), [`linux`](../src/os/linux/node.puck)
or [`web`](../src/os/web/node.puck)), an `entry` instance and module
instances without inputs, ticks or passes. The entry instance exports
[`run`](abi.md#entry-points), whose second parameter can be `&State`.

`worlds` limits the number of concurrent worlds. `retiring` limits
admission while the node reclaims resources.
The [required pools](../src/compiler/worlds.puck) are `code`, `gpu`, `scratch`,
`staging` and `worlds`. See [pool lifetimes](budget.md#5-node-pools-and-admission)
for the additional `saves` pool.

## 8. Worlds

Worlds and nodes share a namespace. A world specifies a positive tick
rate that divides 50,400, its seats, its module instances and a
[budget](budget.md). Write each instance as the module name followed
by its input bindings in parentheses. For example, `Ferry(helm = gamepad)`
binds `helm` by name. `Lamps()` has no inputs. Give repeated instances
distinct names, as in `left: Lamp(on = gamepad)`. Use `from` when renaming
an instance to preserve its state.

`begin` and `tick` can read state, inputs and constants. State writes take
effect immediately. See [tick order](plan.md#4-one-tick-in-order).

**Host requests.** The machine displaying a world reads specially named
exports such as `sound`, `mouse`, `over`, `datagrams`, `commands` and `haptics`.
These exports must use the [expected types](input.md#8-device-requests-and-other-world-exports)
(`W018`).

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
player gives, such as a level or a font. It is read-only and the same on every tick, and empty if nothing is given.
[Tick inputs](input.md#2-tickinput) identify the content by digest.
Replay therefore needs the same bytes. State cannot retain a view of
the data. Treat the bytes as untrusted and check bounds, for example
with `book[at..][0..4] else ...`.

### Scripts

A `script` suspends and resumes across ticks. In this example, `knock`
keeps a door open for two seconds, closes it, then waits for `far`
before incrementing `shut`.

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

**Starting and waiting**

- The caller proves the script's `where` clauses when starting it.
  They remain known until the first `wait`. After an edit, a script
  that would violate a tightened `where` cannot start.
- `wait n` suspends for `n` ticks (`n >= 1`). `wait n seconds` converts
  the duration to the nearest tick, rounding ties up, with a minimum
  of one tick. Examples use 60 Hz. `wait until c` first tests `c` on
  the next tick.
- `knock(at = 2)` schedules the script after this tick's `tick` block.
  If its turn has passed, the script starts next tick. In a function
  taking `own: &State`, use `own.knock(...)`. Restarting resets the
  script. `begin` can also start scripts. No other code can start one.
  The checker reports scripts their module never starts (`E018`).
- Due scripts run in declaration order after `tick`, including when
  `tick` returns early. Call `knock.stop()` from outside the script
  or use `return` inside it. Only population-member scripts can start
  or stop themselves (`E016`).
- `knock.running` works anywhere. `knock.ticks_left` works outside
  functions. Passes use `shown(knock.running)` and `shown(knock.ticks_left)`.
- A script with a return type such as `script knock(...) -> bool` must
  return on every path (`A007`). `knock.answer` is `none` until the script
  returns. It then holds the result until restart or `stop()`.

**Interrupting a wait.** An `until` block checks its condition or deadline
on entry and on every tick spent waiting inside it. For example, use
`until c { ... } else { ... }` or `until 3 seconds { ... }`. When the
condition holds or time expires, control leaves even nested loops and
enters the `else` block if present. Normal completion skips `else`.
If several enclosing limits expire, the outermost wins. Locals used by
the condition need declared types (`A013`). While waiting inside,
`ticks_left` is 1.

**Scripts on array elements.** A first parameter such as `car: &Car`
gives each array element its own script, invoked as `cars[i].ride(to = 3)`.
Scripts run in array order with separate random draws. Assigning `Car()`
stops a script. Copying the struct carries its progress. A struct with
a script cannot cross worlds or appear inside an optional or enum.

**Scripts on population members.** Scripts run in slot order.
In `script graze(id: flock.Id, sheep: &Sheep, ...)` the ID parameter
is optional for a single population. The scheduler determines which
members will run before the first member runs. A start or restart from
the same script takes effect next tick regardless of slot order. A start
from `tick` or an earlier declared script takes effect this tick.

An ID for a removed member ignores starts and stops, reports `false`
for `running` and zero for `ticks_left`. Removal ends the script.
A script that removes its own member can continue until its next wait,
but cannot use the removed member (`E014`). Members cannot contain
arrays of structs with scripts.

**Saved progress and edits.** One instance runs at a time. The wait point,
deadline and live locals contribute to the state hash and survive saves
and replay. Locals needed after a wait require declared types (`A013`)
and cannot contain views or references. A wait invalidates state proofs.
Loop bounds count iterations per tick. Each script may have at most
254 waits (`R013`). Only scripts can wait (`E015`). Waits cannot occur in
callees, `else` blocks, population loops or callbacks.

Edits match waits by their text excluding numbers, then by occurrence
order. Changing a duration preserves an existing deadline. See
[script migration](layout.md#7-zero-initialization-and-derived-migrations) for
incompatible edits and explicit stops such as `migrate { knock.stop() }`.

### Ports

A world can modify only its own state. An `export` exposes an instance's
field or function. A `port` binds that export to an input in another world.

**Reading a field.** With `export state`, a world can expose a field as
`export level = Tide.level`. The reader declares an optional input such
as `input sea: fixed64?`. It receives `none` until the exporter completes
a tick or while it is [stopped](plan.md#a-tick-that-fails). An array
export supplies a read-only view such as `[fixed64; 4]?` and counts
toward the reader's `cpu` budget. Exported structs cannot contain arrays.

**Asking a question.** `export cast = Tide.cast` exposes a function taking
`&State` and an asker parameter such as `asker in 0..160`. Each asking slot
gets an asker number. Local callers use a plain `u32`.

```puck
input net: Tide.cast                        // port net from tide.cast
tick {
  if let caught = net.answer { hold = sat(hold + caught) }
  if lowered and net.ask(size = 20) { casts = wrap(casts + 1) }
}
```

While a question is pending, `net.waits` is true and a second `net.ask(...)`
returns `false`. `net.answer` contains the answer only on the tick when
it arrives. `net.question` retains the last request. Each slot of
`input rods: [Tide.cast; 40]` has its own asker. For a local port, use
`stack(Tide.cast)` or `stack([Tide.cast; 40])`.

An exported script such as `export script carry(who: asker in 0..40, ...) -> bool`
answers when it returns (`N009`). It serves one asker at a time.
A slot's asker number can change between questions. Include a stable key
in the question for persistent player or party data. The [protocol](input.md#questions-and-answers)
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
while waiting and drops it only on [acceptance](input.md#transferring-an-item-between-worlds).
With `seat gamepads from enter`, a question can [bring a player](input.md#transferring-a-player-between-worlds).
Seat and port lengths must match. The result is `bool` or `T?` (`W017`).

**Edits.** `export fish = Tide.cast from cast` preserves asker IDs.
See [switch order](input.md#pending-questions-during-a-plan-change) and [what survives](layout.md#7-zero-initialization-and-derived-migrations).

## 9. Interfaces

An interface lets several modules implement the same set of functions.
Call a function by its interface name, just as you would use a module
name. In the implementing module's declaration, put the interface name
after `implements`. See [Os](../src/os/os.puck) and
[how implementations affect plan keys](plan.md#1-products-and-their-keys).

```puck
interface Tides {
  fn now() -> u64
  fn height(at: u64) -> u32 in 0..=100 pure
}
```

An implementation must provide these functions in declaration order,
with the same ranges and no additional exports. Neither side may export
types or constants, and signatures cannot include structs or enums.
Functions default to the `node` effect. A `pure` implementation can use
scratch memory. Floating-point operations require a floating-point
type in the signature.

## 10. Exports, enums and flag sets

`export` exposes functions, constants, structs, enums, flag sets and
dependent types. Qualify exported names with their module name.

Module boundaries support scalars, vectors, Booleans, pointers, enums,
[views](#11-views), [array-free structs containing these types](../cases/structs-with-views-across-modules.puck)
and references to structs. A parameter can also be a struct containing
an array, which the function may only read.

An unnumbered enum has 1 to 256 variants, as in `enum At { shelf deck(u8 in 0..4) }`.
Use `At.shelf` without a type context and `.shelf` with one (`T037`).
Initialize state explicitly, as in
`rows: [[At; 4]; 2] = .shelf`. Equality compares variant and payload.
Variants have no order. A payload holds whole or fixed-point numbers, their vectors, booleans, enums
or structs of these. A [`match`](#match) names all variants, or has an `else` for the rest, and
can bind a payload with `deck(d)`.

During [migration](layout.md#7-zero-initialization-and-derived-migrations),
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

A *view* refers to a contiguous sequence of elements. It carries an
address and a length, unless the type already specifies the length.
The underlying storage must remain valid while the view is in use.

| Type | Access | Length |
|---|---|---|
| `[T]` | Recursively read-only | Supplied with the view |
| `&[T]` | Writable, convertible to `[T]` | Supplied with the view |
| `[T; N]` | Read-only | Exactly `N` |
| `&[T; N]` | Writable | Exactly `N` |

`length(v)` returns the number of elements as `u64`. `size(v)` returns
the number of bytes. A view can span at most 2³² − 1 bytes.

- Slice with `v[..]`, `v[a..b]`, `v[a..=b]` or `v[a..]`. Indices must be
  nonnegative. A slice is read-only unless you use `&v[..]` or the
  context requires a writable view. Overlapping views observe writes
  in statement order.
- `stack([T; N])` allocates a writable buffer initialized to zeros or
  defaults. A dynamic length is allowed if the checker can prove the
  buffer fits within 1 MiB. `stack(Cursor)` creates a struct in place.
  Use `&cursor` to pass a writable reference to it.
- `stack(value)` allocates and initializes a struct or list, even without
  defaults. `stack([a, b])` gives a writable `&[T; 2]`. Context can supply
  the element type, as in `let counts: &[u64] = stack([1, 2])`.
- For a read-only view use a list directly, as in `let items: [i64] = [5, 1, 4]`,
  `total(of = [a, 2, b])` or `Part(key = key, was = ["then", "before"])`. Elements determine an
  open `T` and evaluate in order in caller storage. Constant numbers may
  use module storage. Only `[]` can stand for a writable view. Shaders
  reject lists (`T011`).

In a raw module, `view_from_pointer([T], p, n)` checks the byte count.
The caller must ensure the memory is valid and remains alive.
`address(v)` recovers the pointer. Integer views support unaligned,
little-endian `load` and `store` operations for integers, integer vectors
and flag sets. To read an enum, load its backing number and convert it,
as in `Exit(load(u32, v))`.

### Room from a source

Use `room([T; n], &source)` to request a writable view `&[T]` of `n`
zero-initialized elements. A [`Memory.Source`](../src/std/README.md)
supplies the storage. For example, an arena exposes its allocator as
`arena.source`. Handle allocation failure with `else` or `if let`.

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

An allocation fails if the source lacks space or the byte count exceeds
2³² − 1. See [failure](#failure) for handling `none` (`T032`). Zero bytes must
represent a valid `T` (`A003`), so a view starts empty even inside a struct.
`room` takes no initial values. For a struct without a valid zero
representation, allocate [optional elements](../cases/room-for-what-may-be-missing.puck)
of type `T?`. They begin as `none`.

Stored views must outlive the function (`E011`). See [lifetimes](#proofs-and-lifetimes)
for how calls retain them.

`room([T; n], &source, old)` resizes a view from the same source. It keeps
the common prefix and zeros any new tail. Zero length frees the view.
Failure leaves `old` intact. A source that [gives its memory back](#functions-that-give-memory-back)
ends every view of it.

Only node code can use `room` (`E002`). An arena can use local storage with
`Arenas.over(of = &arena, room = stack([u8; 1024]))`. Only raw modules
construct a [Memory.Source](../src/std/memory/memory.puck).

### Failure

Use `if let` or `else` when the checker cannot prove an access safe,
a value in range, a conversion such as `u8(n)` valid or a divisor nonzero.
These constructs also handle `view_from_pointer` and calls that return `T?`.

- On a binding or assignment, an `else` block must exit with `return`,
  `break` or `continue`. This prevents a later read of an unassigned value.
- A standalone call without a result can continue after failure,
  as in `step(at = i) else { missed = true }`.
- `let _ = e` discards a `T?` or the result of `room` without `else`.
  Reads within `e` still need proof.

**Fallback expressions.** In `a else b`, the program evaluates `b`
only when `a` fails. Use this form in bindings, assignments, returns and
arguments, or as the final value of a block or arm. For example,
`f(x = v[i] else 0)` passes zero for an invalid index. Parenthesize
the fallback elsewhere. Conditions, returns and right operands of
`and`, `or` and `then` require proof.

Before `else`, integers use [exact width](#operators-and-loops), including
inside a conversion such as `u8(a + b) else 0`. Vector lanes still need
proof except inside `sum`. Without an expected type, as in an
[operand](../cases/else-as-an-operand.puck) or an untyped binding, `a`
must fit the type it would have without `else`. For example, with `i8`
operands, `x ^ (x + (if n > 3 then x else y) else y)` uses `y` if the sum
exceeds the `i8` range. The type of `n` and the types of arguments to any
nested calls do not determine that range. Operators without exact width
require their operands to fit. Thus `(a + b) ^ c else 0` gives 0 when
`a + b` fails to fit.

**Branches.** Use parentheses to disambiguate an `if` with a fallback
(`S010`). In `(if a then b else c) else d`, the fallback covers both
branches. In `if a then b else (c else d)`, it covers only `c`.

When a `match` or `if` supplies [all or part of an expression](../cases/else-behind-a-match.puck),
a surrounding `else` covers the final value of every nested branch.
An integer there remains exact until the whole result must fit.
Other failures in that value also select the fallback. This applies
to values a `T?` can hold. For a view, reference or floating-point
result, each branch needs its own proof.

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

In the example, `count / by` is a statement before the arm's final
expression. It needs its own proof or fallback. The checker rejects a
redundant `else` (`T032`) unless the function has several type or lane
versions and [another version needs it](../cases/else-for-some-types.puck).

**Optional values.** A `T?` holds an integer or fixed-point number,
vector, `bool`, enum or struct of these. Its default is `none`.
A narrower optional such as `u32 in 0..=9?` can supply a `u32?`.
Functions can also return optional views or floating-point numbers,
as in `-> [T]?`. The caller must unwrap such results immediately.

Compare directly with `none` or compare a call with a value, as in
`previous_prime(n = 3) == 2`. Both operands run in written order,
even if the call returns `none`. Unwrap an optional before `match` (`T032`).

### Proofs and lifetimes

**Bounds across expressions.** In addition to [ranges](#how-the-checker-infers-ranges),
the checker tracks relations such as `a + k <= b` between integer names
and named view lengths. A cast that preserves the value also preserves
the relation. Bind products, calls and vector lanes to names first.

- `let x = y + k` establishes equality. `taken <= 4 - bag` implies
  `bag + taken <= 4`. Bounds on `min`, `max` and `clamp` propagate to
  their arguments. The sum `a + b` is at least `a + low(b)`, so
  `v[a..a + b]` has length `b` when `b >= 0`.
- Linear relations are transitive and survive writes to intermediate
  names. A loop invariant must hold across one iteration, including
  paths that use `break` or `continue`.
- For `low <= high`, the midpoint `low + (high - low) / 2` and the
  nonnegative midpoint `(low + high) / 2` stay between the endpoints.
  Both are strictly below `high` when `low < high`.
- For `a, b >= 0`: `a / b`, `a % b`, `a >> n`, `a & b`, `a - b` are ≤ `a`; `a % b < b`; `(a & b) <= b`; `a / 2 < a` for `a > 0`; `(a * b) >> n <= b` when `a < 2ⁿ`.
- Constant integer division obeys `k * (x / k) <= x` and leaves out less than `k`, so `x / 8 * 8..x` has at most 7 turns (`for k in 0..n / 64` proves `k * 64 + 64 <= n`; `>> 2` counts as `/ 4`).
- `let s = v[0..n]` implies `length(s) <= n`. Slices retain length bounds
  for constant starts and offsets from the same base, as in `v[n - 8..n]`.
  `wrap` and `sat` discard relations. A `for` counter retains its initial
  bounds only inside the loop.

**Borrowing storage**

References and fixed-length views bind as parameters or inferred locals.
Views can nest in structs within views. State, inputs, cells and foreign
calls exclude views. [Constant tables](#built-ins) can supply static views.

A local buffer cannot escape through a return value, a store or a call
(`E011`). The same lifetime applies to memory allocated through an
[arena](../src/std/memory/arenas.puck) or [buffer](../src/std/memory/buffers.puck)
backed by that local storage. A caller's allocator cannot remain attached
to it. For a block, the checker treats this storage as belonging to the
enclosing function until it returns.

The checker traces parameters and nested views through calls, including
recursive calls. It records which views can reach a result, another
parameter or allocated storage. For example, the temporary list in
`w.said(form = "$ of $", with = [a, b])` is safe if the function retains
only the texts. A change to an exported function's retention behavior
changes its [interface](plan.md#1-products-and-their-keys) and invalidates
callers.

**Released memory.** Once memory has been released, you cannot read,
write or pass a view of it (`E019`). Copies of a view still refer to the
same memory. Copy the data you need before releasing the storage, or
obtain a new valid view. The example below saves a byte before resetting
the arena.

```puck
let first = room([u8; 16], &arena.source) else { return 0 }
let kept = first[0]
arena.reset(0)
return kept        // `first[0]` here is E019
```

**What the checker tracks.** The checker follows views through structs,
lists, optionals, callbacks, loops, branches and calls. The diagnostic
identifies the use, the release site and the function that declared the
release. If the relationship between struct members matters, it also
identifies the function that established it.

- A call fails the check if the callee releases memory and later reads a
  view of it supplied by the caller. The checker considers the contents
  at the call. Later stores by the caller cannot justify that read.
  A view stored and invalidated by the callee remains invalid on return.
  Copying an already invalid view into a member also leaves it invalid.
- Allocations made by a call count from that call. Resetting to an earlier
  mark invalidates them. A later mark preserves them. A callee can reset
  allocations made by a callback during the call. A callback can also
  release memory supplied to the callee. In a loop, repeating the same
  `stack` allocation ends the previous iteration's buffer.
- A new struct initially has no stored views. For incoming structs, the
  checker uses relationships established by other functions in the module.
  These relationships apply separately to each element in an array.
- A reference selected by `if c then &p.a else &p.b` can refer to either
  member. Repeating the same test can identify the selected one. If a
  function closes and empties the selected struct, that struct is now
  empty and the other remains unchanged.
- A store to `all[k]` with unknown `k` can affect any element. The checker
  accounts for both the new and previous views in each possible element.
  A later `all[1] = x` replaces the view at index 1. After every element
  has been overwritten, a loop sees none of the previous views.
  Known outer indices still distinguish `slots[1].texts[k]` from
  `slots[0].texts`. Within one iteration, repeated access through the
  same `all[k]` observes the stored value until its memory is released.

**Limits of the analysis.** The checker reports only relationships it can
trace. Views obtained through an address or foreign function are unchecked.
A view can refer to any number of places. If a call receives `all[k]` for
unknown `k`, the checker does not invalidate the views the call stores
there on a reset to an earlier mark.

`ends of` invalidates the views stored in `of`. If `of` has no source of
its own, as with a list, this also invalidates other views of the same
memory. If `of` contains its own source, its views could refer to other
sources. The checker then leaves independent views held by the caller
valid.

`puckc check` identifies functions where it lost track of a view.
The analysis can lose track of a member, exceed four nested views, or
reach a loop or call limit. A function summarizes up to two levels of
views in its arguments for callers. `link`, `compose` and `run` leave
these reports to `check`.

**Resizing and aliases.** When a [list grows](../src/std/collections/growable.puck),
the checker invalidates views of its old block if the source's member
default declares [`frees`](../src/std/memory/memory.puck). Both a
[heap](../src/std/memory/heaps.puck) and a [buffer](../src/std/memory/buffers.puck)
do this. A source with a `resize` function must declare whether it frees
or keeps the old storage ([`E019`](../cases/refused/E019-a-silent-source.puck)).
An arena or reserve keeps it.

A [copy of a source](../cases/refused/E019-grown-in-a-supply.puck),
such as one in a supply, inherits this behavior. The checker tracks
the relationship when [another function initializes both members of
a struct](../cases/refused/E019-opened-elsewhere.puck) or when the caller
passes the supply itself. It cannot reject uses through an untracked copy
of a source. Returning an element to its list preserves its identity.
In a raw module, a reset to a number that the checker cannot identify
as a mark causes no inferred invalidation.

Foreign and interface functions, raw functions taking addresses and
handed blocks count as keeping everything passed to them. A view keeps
its element type across a call, including inside another view or array.
Raw code that reinterprets storage through `address` must ensure it lives
long enough.

**References to payloads.** `if let b = &brick[i]` and `match &key[k].at`
bind struct payloads in place. A possible write to the enclosing enum
or optional invalidates the reference (`E014`). So does passing writable
storage containing that value, or calling or forwarding a callback.

## Formatting

`puckc format` indents by two spaces and treats 120 columns as a soft
limit. Formatting an already formatted file leaves it unchanged.

## Documentation

`///` [comments](words.md#comments) document modules, exports, interface
functions and exported members, variants and state fields.

**Links in comments.** Use `[name]`, `[Module.name]` or `[Module.Struct.member]`
in either kind of comment. A link can refer to a parameter or member in
scope. You don't need to import a module just to link to it. Backticks or
a `(` immediately after the closing bracket suppress name resolution.

- An unresolved link produces `D002`.
- In `///` comments, enclose names that contain `_` in links or backticks
  unless they're all uppercase (`D003`).
- `puckc rename`, `puckc change` and `puckc move` update these links.
  `puckc ask` lists them.

For built-ins, `puckc ask` quotes prose from this page and the
[arithmetic reference](arithmetic.md). It skips paragraphs that start with
a table, dash or code fence. See [Pages](../cases/README.md#pages) for
the meaning of a `puck` fence.

**Examples and properties.** A function, constant, script, `begin` or
`tick` can have any number of `property` and `example` blocks, followed by
[workloads](#what-a-function-usually-gets). Each block runs in isolation.
An example can call the nearest preceding property with `property(...)`.

In either block you can use `if`, `match`, `while`, `var` and early returns.
A condition on a line by itself is an assertion. If it's false, the
block fails. A statement such as `return x == 0` checks the condition and
ends the block. Reaching the end of the block counts as a pass.

```puck
property(x: u32) {
  if x == 0 { return true }
  let h = half(x = x) else { return x % 2 == 1 }
  h < x
  h * 2 == x
}
```

In this property, zero passes immediately. If `half` returns `none`,
the input must be odd. Otherwise, both assertions about `h` must hold.

`stack(State)` and `stack(Keys.State)` initialize the state with its
defaults. They also run `begin` unless the block calls it explicitly or
the owner has inputs. Blocks can call concrete modules, including node
code. Host calls, libraries, cells, unbounded loops and optional CPU
instructions are unavailable (`X002`).

**Input generation.** A property accepts integers, fixed-point numbers,
vectors, booleans, enums, structs, optionals, read-only views and
[populations](#populations). The [generator](../src/compiler/tried.puck)
produces the same inputs on every machine.
- Where there are at most 400 inputs, it tries each of them, whatever their types are and however
  long one takes. It also tries all of more, up to millions, where the drawn ones took few steps.
- Else it draws 400 at first. The numbers that the code names, and those beside them, come more
  often.
- The generator combines boundary values. It tries setting all numbers to
  their minima, maxima, 0 or 1, and pairs the endpoints of different
  numbers. Lanes, members and view elements count as numbers. It tries
  empty, full and intermediate lengths. For these trials a full view has
  40 elements. A full population uses all its slots, up to 4096.
- For each of the first 12 numbers named in the code, the generator fills
  one parameter with that value and sets the others to boundary values.
  It also tries the number in views of length 1, 2 and 40.
- For views and numbers with few possible values, such as bytes, it draws
  400 more inputs. A third use numbers named in the code. A view element
  can take any value of its numeric type.

Generated structs satisfy their `where` clauses. There's no need to
repeat those checks. If fewer than 32 can be
made, the block fails (`X004`).

**Execution limits.** The trial runner measures work in interpreter steps
so that processor speed doesn't determine coverage. When it uses up the
step budget, machine code continues alone. For a block without any `check`,
the runner reports how many inputs it tried before stopping.
[Machine trials](../src/compiler/trial_code.puck) run separately and can
exercise both targets on a capable processor. The interpreter explains
failures.

**Memory checks.** A block must stay within the storage it receives.
The interpreter stops on an access outside a view. Machine trials run
each input with a view or array twice, placing inaccessible memory pages
next to the input. On the first run the guard page follows the last
byte. On the second it precedes the first byte. Even a one-byte overrun
or underrun can then cause a fault, whether or not it affects the result.
The failure identifies the parameter, address and distance beyond the
boundary.

A buffer the block creates with `stack` shares its frame with other
storage. The guard pages can't detect an access that crosses from one
local buffer into another. See the [raw code example](../cases/loops-where-memory-ends.puck)
for tests that write to supplied storage.

### What is the same

An `identity` states that two expressions give exactly the same value.
You can write an `identity` wherever you can write a `property`. The two
blocks use the same input generator.

```puck
identity(x: u32) { gather2(x = spread2(x = x)) == x via spaced(x, 2) }

identity(a: T, b: T) {
  gcd(a = a, b = 0) => a
  gcd(a = a, b = b) == gcd(a = b, b = a)
}

identity(n: T) { wrap(n * inverse_mod_power_of_two(n = n)) => 1 when bits(T) <= 128 and n % 2 == 1 }
```

Each line declares one identity. The two forms use the same notation as
the [built-in operator rules](../src/std/maths/operatorrules.puck).

- `left == right` tests equality. It leaves the compiled program unchanged.
- `left => right` also authorizes the compiler to replace the left side
  with the right side. The equality must hold for
  [every applicable input](#what-the-arrow-changes).

An optional `when` condition at the end of the line restricts the inputs.
Both sides can rely on it. If a limit applies to just one parameter,
put it in the type, as in `to: T in 1..`.

**Checking an identity.** The runner tests each version of the function
as it would a `property`, except the `float32` version.

- Both sides must give the same value on every input that meets the
  condition (`X004`). At least 32 inputs must meet it. If the runner
  tests every possible input, one matching input suffices.
- A condition on the type alone, such as `bits(T) <= 128`, excludes
  versions that fail the condition. At least one version must qualify.
- Each line must call the function the block describes. With `=>`, the
  call must appear on the left.
- If the call doesn't specify a version, as in `low_mask(count = 0) => 0`,
  it selects the version under test. This also applies to a `property`.

**Restrictions on replacements (`X011`).** The right side must use no
parameter name more often than the left. It must make fewer calls, with
one exception. It may make the same number if it reduces the number of
calls to the function under test and every function it calls more often
appears earlier in the same module. These rules ensure that rewriting
eventually stops, even with identities from different modules applied in
any order.

The compiler can check parameter ranges at a call site, but can't ask
whether an arbitrary integer is a valid enum value. On the left of `=>`,
pass an enum, optional or struct with a `where` clause directly to a
function expecting that type. For a `Sort` named `s`, use `price(s = s)`.
Converting it first, as in `price(x = u8(s))`, loses the type information
the compiler needs.

#### Round trips

The identity `g(f(x)) == x` tests whether `g` undoes `f`. If the
two functions make matching mistakes, the round trip can still pass.
Use `via` to calculate the expected intermediate value independently.
For example, `via spaced(x, 2)` in the first identity above checks the
result of `spread2` before `gather2` reverses it. Comparing both values
helps identify which function failed. The expression after `via` must
call neither function, even indirectly through a helper (`X011`).

#### What the arrow changes

The compiler can [apply a replacement](../src/compiler/swaps.puck)
to a matching call in any module of a program or world. For example,
`gcd(a = y, b = 0)` can become `y`.

**Proving a replacement.** An identity that fails for just one input
out of 2⁶⁴ could change a program. A sample could easily miss it. The
compiler therefore [requires evidence for every input](../src/compiler/settled.puck).
There are three possible outcomes.

- **Proved.** The [prover](../src/compiler/proofs.puck) simplifies the two
  sides to identical code or establishes that [no input can produce
  different bits](../src/compiler/bit_proofs.puck). Alternatively, the
  interpreter can check all inputs if there are at most 65,536 combinations
  and the check fits within 2²⁵ steps. One `u16` or two `u8` parameters
  each give 65,536 combinations. For a struct with a `where` clause, only
  values that satisfy the clause count.
- **Counterexample (`X004`).** The search finds an input for which the code
  actually returns different results. The diagnostic includes the input.
- **Inconclusive (`X011`).** The search reaches a limit or encounters an
  operation it can't reason about. The compiler explains why and rejects
  the replacement. Use `==` to keep the test, or restrict the parameter
  ranges enough for exhaustive testing.

A line needs a proof for every applicable version of the function.
If one lacks a proof, the compiler uses the line for none of them.
The diagnostic lists the versions it proved. You can use a type condition
to restrict the replacement and test the other versions separately.

```puck
identity(x: T, to: T in 1..) {
  align_down(x = x, to = to) => x when bits(T) <= 128 and x % to == 0
  align_down(x = x, to = to) == x when bits(T) > 128 and x % to == 0
}
```

**Checking the cost of a replacement.** A correct replacement can still
make code slower or larger. For each version of the function, the compiler
[estimates the cost](../src/compiler/weighed.puck) of both sides as
separate code for the baseline target. It uses up to 400 inputs that
satisfy `when`.

The compiler compares usual time, longest time and code size, including
any functions the code still calls. For any one of those measures,
it rejects the replacement (`X011`) if the increase exceeds **both**
25% and the minimum difference the model can distinguish. The minimum
is one cycle (about 0.29 ns) for time or 16 bytes for size. The 25%
margin reflects the model's accuracy target on a Steam Deck. A time
with no known bound exceeds any bounded time.

The diagnostic shows both estimates. You can still use `==` to test
an equality without authorizing a replacement.

```puck
identity(a: u32) {
  small(a = a) => (a << 29) >> 29
  small(a = a) == a % 1000003 % 8 when a < 1000
}
```

The longest-time estimate ignores `when`. Estimates depend on the cost
model and the code for the two sides. Other identities don't affect
them, and they agree across machines. When the model changes, the next
check estimates costs again for the library and worlds. If a replacement
now exceeds the margin, the person changing the model must address the
diagnostic as part of that change.

**When checks run.** Every command that checks the module also checks its
identities, including `run`, `build`, `compose`, `serve` and `link`.
The compiler [caches proofs](../src/puckc/README.md#what-a-save-does-again)
until the relevant code or a dependency changes. Renaming a function or
editing a comment doesn't invalidate a proof. Search limits count steps
and logic gates, so elapsed time on a particular machine doesn't affect
the generated code.

`puckc proofs` checks the built-in operator rules and lists the library's
`=>` identities. Use `puckc proofs <path>...` to inspect identities in
specific sources and their dependencies. For each version, the report
gives the proof or test result, both costs and the number of calls that
use each side. It also counts all calls to the functions involved and
[explains why calls remain unchanged](../src/puckc/README.md).

`why`, constant evaluation in the checker and block trials use the
original code. Generated machine code includes the replacements the
compiler selected.

A module that implements an interface can use its identities internally.
The interface makes no promises about them. A `=>` identity can't call
through an interface because another program may supply a different
implementation.

**Selecting a replacement at a call site.** The compiler applies
identities before inlining, the step that inserts a function's body
into its caller. It checks all of the following conditions.

- **Expression shape.** The left side consists of calls and operators.
  The right side can also contain branches and bounded loops, such as
  the loop in a 256-bit division.
- **Effects.** Apart from time, the behavior must be identical. Every
  function the identity calls operates on values alone, avoids recursion
  and bounds all its loops. No operation can terminate the program.
  A loop that could reach its `bound` would violate this condition.
- **Input constraints.** The compiler must establish the `when` condition
  and the parameter constraints from constants, known ranges or a
  surrounding `if`. It can rely on a range already required by a function
  on the left.
- **Calls removed.** The replacement must remove more calls than it adds.
  Equal counts are allowed for an identity with equal counts on both
  sides. A call whose result is also used elsewhere stays in the program.
- **Call graph.** No function on the right may lead back to the function
  being replaced.
- **Local cost.** With the constants and ranges known at the call site,
  the right side must cost no more than the left. For example, replacing
  a division with a product may help for `over(a = a, b = 1u32 << n)`.
  If `n` is known to be 3, the original division takes just one shift.
  The compiler can keep it without a diagnostic.

When the usual times tie, the compiler prefers fewer bytes. If sizes
also tie, it takes the right side. A loop with no known iteration bound
makes a side more expensive than one with only bounded loops. When both
sides have such loops, the model uses 100 iterations for each. If it
can't estimate either side, the compiler keeps the original call.
`puckc proofs` reports a missing estimate at the declaration.

The compiler rejects a replacement that can never apply and explains
why (`X011`). It leaves shaders unchanged.

Use `property` for an approximate result. For instance, if two inverse
rotations introduce a rounding error, the property can specify the
allowed error. A property can also test text that has several valid
representations.

#### Operator rewrite rules

A `rules` block defines rewrites for expressions built from operators.
The compiler tries the rules in declaration order and replaces each match
of the left side with the right side. Only the library module
[OperatorRules](../src/std/maths/operatorrules.puck) can declare these
blocks (`X012`).

```puck
/// What multiplies and divides by a power of two.
export rules shifts(x, a: const) {
  x * a => x << log(a) when power(a)
  x / a => x >> log(a) when power(a) and unsigned(x)
}
```

An `identity` refers to a particular function. Its typed parameters let
the checker generate and test code for both sides. An operator rule
applies to every type that matches its pattern and conditions. Testing
values of one type can't establish that the rule holds for the others.
A rule can also inspect facts available to the compiler, such as whether
another expression uses an intermediate result.

**Writing a rule.**

- List untyped names in parentheses after the block name. Mark a constant
  with `: const`. Every name used on the right or in a condition must
  appear on the left.
- The compiler evaluates constant expressions exactly. A rule doesn't
  apply if its result won't fit the type.
- Operands paired by an operator on the left have the same type. On the
  right, a pairing must follow from the left side or from `when`. For
  example, `bits(x) == bits(y) and unsigned(x) and unsigned(y)` establishes
  equal width and signedness. Both sides must have the same result type.
- For a new `+`, `-`, `*` or `<<`, the rule asserts that the result fits
  if every operation it replaces fit. Otherwise, and inside `wrap`, the
  result consists of the low bits.
- When the outermost operation saturates, a rule can apply only if the
  right side introduces no new operation and all the inner operations
  are known to fit. For example, `sat(wrap(x + y) - x)` can differ from `y`.
- The compiler represents `x < b` for a constant `b` as `x <= b - 1`.
  Match comparisons with `<=` and `>=`.
- A side has at most 64 names, numbers and operations, and a left side at most 6 operators whose
  operands can trade places, such as `+`. There is no other limit: a rule reads as deep as its left
  side goes.
- Rules apply to scalar values. They leave vectors unchanged.

Rules support the operators, `if`, `min`, `max`, `clamp`, `abs`, `rotl`,
`rotr`, conversions such as `i64(x)` and, on the left, `raw`. The following
terms have special meanings in rules.

| Term | Allowed in | Meaning |
|---|---|---|
| `wrap(e)` | Right side | Keep the low bits of the result. |
| `word(x)` | Right side, `when` | Interpret the bits of `x` as `u32`, or `u64` if wider than 32 bits. |
| `low(x)`, `high(x)` | Right side, `when` | Known lower and upper bounds for `x`. |
| `bits(x)`, `top(x)` | Right side, `when` | Width of the type of `x` in bits, and its maximum value for types up to 64 bits. |
| `one(x)` | Right side, `when` | Multiplicative identity for `x`, the value that leaves `x` unchanged when multiplied by it. |
| `log(a)`, `fill(a)`, `inverse(a)` | Right side, `when` | Position of the highest set bit, mask of ones through that bit, and multiplicative inverse of odd `a` modulo 2⁶⁴. |
| `odd(a)`, `power(a)` | `when` | Tests whether a constant is odd or a power of two, respectively. |
| `nonzero(x)`, `unsigned(x)` | `when` | Tests whether `x` is known to be nonzero or its type is unsigned, respectively. |
| `exact(x)`, `any(x)` | `when` | Always true. Extend the default domain of integers and booleans to include fixed-point numbers or all types, respectively. |
| `once` | `when` | No other use of an intermediate result on the left. |
| `fits` | `when` | Every operation on the left asserts that its result fits. |

##### Proving a rule for all supported types

A rule must hold for every type allowed by its left side and its `when`
condition. If it works only for certain types, restrict it to those types.

`puckc proofs '<rule>'` asks the [prover](../src/compiler/rule_domains.puck)
to check each type. The report lists the types for which the proof
succeeds, gives counterexamples for types that violate the rule and
identifies the types for which the result is inconclusive. When possible,
it suggests a condition that selects exactly the proved types.
`puckc proofs` performs the same checks on the compiler's rules.

##### Why rewriting terminates

One replacement can expose a match for another rule. For example,
`x % a` can become `x - x / a * a`, and the division in that expression
can become a shift. To prevent infinite rewriting, every rule must
produce an expression [lower in a common ordering](../src/compiler/checker/rule_order.puck)
than its left side (`X012`). The compiler can check each rule independently.
Together they must terminate in any order. The operator weights,
from heaviest to lightest, are

`%` · `/` · `*` · `clamp` · `min` `max` · `if` · `and` `or` · `==` `!=` `<` `<=` `>` `>=` · `not` ·
`abs` · `+` `-` · `-x` · `>>` · `<<` · `rotr` · `rotl` · `&` `|` `^` · `~` · conversions · names · constants

The right side is lower than the left if any of these conditions holds.

- It's a proper subexpression of the left side, as in `x & a => x`.
- Its outer operator is lighter and each operand is lower than the
  **entire** left side. For instance, `x % a => x - x / a * a` qualifies
  even though the right side contains more operators.
- The outer operators have equal weight and the operands on the right
  are lower as a group. Operand order doesn't matter. For example,
  `x + a + b => x + (a + b)` qualifies when `a` and `b` are constants.
  Swapping operands in `x | y => y | x` makes no progress.

An expression made entirely of constants counts as one constant. All
constants have the same weight. If constants are the only difference,
the compiler compares their values. A smaller absolute value ranks
lower. For equal magnitudes the nonnegative value ranks lower. The
`when` condition must establish this, as in `x % a => x % -a when a < 0`
or `b >= 0 and b < a` for replacing `a` with `b`.

For booleans, `&`, `|` and `^` have the same weight as `and`. A rule
that accepts any type must also decrease for that weighting.

**Rewrite limit.** As a safeguard, the [compiler pass](../src/compiler/values.puck)
allows a chain of at most 100 rewrites from a single operation. If
another rule would apply, compilation fails (`RUL01`). Stopping at the
limit would let the limit itself determine the code. The diagnostic
includes the function, location, original expression and most recent
rules.

If an equality fails the ordering check, consider reversing it.
Processor-specific forms belong in [instruction selection](../src/compiler/selection.puck),
which translates the remaining expressions into machine instructions.

A `rules` block is a constant `[u8]` with one line of text per rule.
At startup the compiler reads the rules it was built with. Editing
a block in the program being compiled doesn't change that compiler.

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

End the block with a call to the function it describes. A typed `let`
can select an overload. The estimate covers that call, even when it
returns `none`. The compiler can fold literals into the generated code.
It treats drawn parameters as variable inputs.

A false condition or an early return discards a draw. In the second
example above, `inverse` contributes to the estimate only when `about`
returns a value. If a function has multiple workloads, give each a
distinct name.

## Diagnostics

`puckc check --fix` applies only [edits marked `fix`](words.md#messages).
Use `--json` for JSON Lines output, one object per diagnostic. With both
options, the output includes only diagnostics that remain after the fixes.

A diagnostic for a missing name groups other uses under `also`. The
checker suppresses dependent diagnostics until you fix the earlier
errors.

`puckc explain` lists each code with a one-sentence description of its
rule. In a checkout, supply a code or `code.case` to see a
[rejected program and its correction](../cases/README.md#explanations).

`// says` marks a [diagnostic case](../cases/README.md). `--fix` leaves
it untouched.
