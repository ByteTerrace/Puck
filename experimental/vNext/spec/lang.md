# Language reference

[Make a world](author.md) · [Numeric results](arithmetic.md) · [Effects](pir.md#4-effects-and-the-verifier)

| Look up | Rules |
|---|---|
| Expressions | [Literals](#types-and-literals) · [Operators and loops](#operators-and-loops) · [Exact width](#exact-width) · [Built-ins](#built-ins) · [Tables](#constant-tables) · [Queries](#queries) |
| Proofs | [Ranges](#ranges) · [Inference](#how-the-checker-infers-ranges) · [Facts](#facts) · [Failure and `?`](#failure) · [Lifetimes](#proofs-and-lifetimes) |
| Functions | [Calls](#bindings-and-calls) · [Recursion](#functions-that-call-themselves) · [Numeric types](#functions-for-several-types) · [Blocks](#behaviour-handed-to-a-function) · [Open types](#a-type-left-open) |
| Data | [Arrays and references](#6-arrays-and-references) · [Populations](#populations) · [Enums and flags](#10-exports-enums-and-flag-sets) · [Views](#11-views) · [Allocation](#room-from-a-source) |
| Simulation | [Worlds](#8-worlds) · [Seats](#3-seats) · [Scripts](#scripts) · [Ports](#ports) · [Random draws](#random-draws) · [Migration](#2-migration) |
| Platform | [Passes](#passes) · [Shader functions](#shader-functions) · [Nodes](#7-nodes) · [Raw modules](#5-node-and-stub-code) · [Interfaces](#9-interfaces) |
| Checks | [Documentation and tests](#documentation) · [Workloads](#what-a-function-usually-gets) · [Diagnostics](#diagnostics) |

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

A character literal is a bare integer. `'0'` is 48. Use one printable ASCII
character or `\n`, `\r`, `\t`, `\0`, `\'`, `\\` or `\u{0}` through `\u{7F}`.
Convert to set the width, as in `u8('0')`.

### Passes

`pass scaled: compute(777) { kernel(i: element_index) -> u32 { u32(i) * 2 } }`
produces one value per element for this frame. The count is a constant in
`1..=4194240`. The index is an `i32` in `0..777` here. Return a 32-bit or
64-bit number or vector. A later kernel, vertex or fragment in this module can read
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

Changing units alone leaves the layout unchanged. To convert a `u32` field,
declare `millilitres: u64 = 0` and `retired litres` in `state`. Beside it write
`migrate { millilitres = u64(old.litres) * 1000 }`.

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

With `state { lit: u32 in 0..=24 }`, `lit - 1` can be −1. Guard the write
with `if lit >= 1 { lit -= 1 }`. A [loop](#counting-in-loops) tracks a local or
a tick’s own field. Through `own: &State`, count in a local and write once.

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

##### Counting in loops

In `for i in a..b`, `i` is at least the lower end of `a`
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
- Use at most 16 names of degree at most 15 each. Multiplying `degree + 1` across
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
- An untyped `let` can preserve an exact integer expression beyond its inferred
  type T. This applies without `else` to `+ - *` and unary `-` over literals,
  names, lanes, members and elements of one integer type. Evaluation happens
  once. Reads stay exact in [exact width](#exact-width) contexts, including
  `wrap`, and must fit T elsewhere. For `n: u32 in 0..=9`, `let d = n - 9`
  gives `d` type `u32`, yet `d < 0` compares down to −9. Declare T with `else`.
- `x += e` assigns `x + (e)`. Like `-=`, `*=` and `/=`, it evaluates the
  place once, reads its old value, then evaluates `e`. None yields a value.
- Name struct members and call arguments in declaration order. `positional fn`
  and variadic foreign functions take unnamed arguments. Built-ins are
  positional except `atomic_compare_exchange`, `add_carry`, `sub_borrow`, `cpuid` and SHA steps.
  A type argument always comes first and takes no name.
- `positional struct` takes unnamed members in order. Omit trailing defaults.
  Where the destination specifies the struct, a tuple of at least two values
  suffices, as in [table rows](../cases/spellings.puck). A positional struct needs
  at least two members. If the first is a `ptr`, require another argument
  so `Spelling(p)` still reads from an address (`T010`).
- Functions use `return`. A call may end a statement block. Shader stages
  end with their value.
- A function may call itself if it [states how deep](#functions-that-call-themselves).

### Facts

`fn left(bag: u32, taken: u32) -> u32 where taken <= bag { return bag - taken }`
requires proof at the call or an `else`. The body assumes the fact. Shaders
must prove it. Put any type constraints first in a separate `where`.

- What is said of `result` is proved at each `return` and known after the call.
  For `T?` it speaks of the value that is there. `-> u32 in 0..n` is the short
  way to say `result < n`.
- A fact compares sums and differences of whole or fixed-point numbers up to
  64 bits, times constants, and the lengths of views, with `<`, `<=`, `==`,
  `>=` or `>`. Join several with `and`. `all(least <= greatest)` says it of each
  lane of two vectors (`T047`).
  Each normalized inequality allows four names, coefficients of magnitude
  at most 2³¹ − 1 and a constant of magnitude at most 2⁹⁶ in stored steps.
  The checker rejects empty parameter ranges and comparisons whose opposites
  follow from the others. Facts cross modules with the signature. Foreign
  entry points and functions that answer questions cannot require them.

#### Struct facts

`struct Span { low: i32 = 0 high: i32 = 0 } where low <= high` must hold
at construction, at every write to either member or lane and for defaults,
including zero in `stack`. Readers can rely on it. To change both together,
assign `s = Span(low = a, high = b)`.

Seats, ports, questions and answers check ranges and facts before the tick.
When an edit strengthens a fact in state, `puckc run` resets all named members
of each invalid struct to their defaults and reports the count. A player
plan needs `migrate` to repair them (`LAY08`).

#### State facts

`state { cash: u32 = 100 debt: u32 = 0 } where cash + debt == 100`
allows separate writes between checks. Use integer or fixed-point fields.
Raw state cannot declare facts because other code can change it.

| Boundary | Rule |
|---|---|
| Defaults | Prove the fact. |
| Entry to `begin`, `tick` or a function taking `&State` | Assume it. |
| Each exit from these or `migrate`, including `return` | Prove it. |
| Passing state, even from a test with `stack(State)` | Prove it before the call and assume it afterwards. |
| Script | Change named fields through a function taking `&State`. |

The checker tracks exact integer updates like `cash -= pay` followed by
`debt += pay` through the sum. Fixed-point writes, `wrap` and `sat` end
that proof. Both branches must restore it. A loop writing a named field
loses the fact.

### Functions that call themselves

Each recursive cycle needs a depth limit. Limits apply per outside call,
including that call and every tail call, even if compiled as a jump.

| Header | Guarantee |
|---|---|
| `depth 64 bound 4096` | At most 64 active calls and 4,096 calls in total. |
| `depth left + 1` | Prove a sum of parameters, view lengths and constants strictly decreases at each recursive step. No depth counter. |
| `bound N` | Use N for both limits. |

Depth must stay in `1..=65536`. Omit `bound` only if depth permits at most
2³² − 1 calls. Exceeding a counted limit takes the recursive call’s `else`
or faults. Mutually recursive functions share counted limits and must agree
on them. Each path round the cycle passes a declared depth.

Pass references, views, `&State` and open types as usual. Forward an existing
block only. A block cannot contain a recursive call. Scripts cannot call
themselves. Shaders forbid recursion because SPIR-V does.

### Functions for several types

`fn twice(x: T) -> T where T in integer { return wrap(x + x) }`
checks each type in the group at definition.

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
Vector functions exclude 256-bit integers. Choose a version by argument types,
then expected result, then bare numbers. Ranges never select a type. Conflicting
types fail. A mixed integer expression supplies no type. A bare decimal excludes
integers. Between fixed-point types, bare numbers prefer `fixed64`. In a plain
function a call with only bare numbers needs result context. Ticks, migrations,
examples, properties and constants exclude `float32`. Properties run for each
remaining type. Shaders can select fixed point through arguments.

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
including conversions.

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

A `fn(i: u32)` parameter takes a block like `do = (i) { ... }`, a function
name or another such parameter. Name each argument or use `_`. The function
must accept the whole input range and respect the result range. To call
one with preconditions, prove them inside a block.

- The last expression in each final branch gives the result. `return`,
  `break` and `continue` cannot leave the block. Return a `bool` to signal a stop.
- A block reads and writes enclosing variables. It can run zero or many times,
  in any order with sibling blocks. After a write, assume only the declared
  range outside. A call writing through a block stands alone and cannot also
  take `&state`. Read array-bearing structs in place or pass an index into a view.
- Behaviour exists only at compile time. Call it or forward it. Each call
  specializes the function, including in shaders and across modules whose
  [bodies travel](plan.md#1-products-and-their-keys). Raw modules cannot
  export it. Tests pass blocks as usual. Timing requires a `workload`.

### A type left open

`where T in any` admits numbers, vectors, `bool`, enums, population IDs and
structs of these. Pass indices for structs containing arrays. A body checked
once at definition may move, store, pass, return, compare (`== !=`) and
[hash](#built-ins) a T. It knows no members, order or size. Supply a
[block](#behaviour-handed-to-a-function) for other operations and `&[T]` for space.

- Infer T from views, references and structs first, then typed values, then
  the expected result. All must agree. Bare numbers give no type.
- `where T in zeroed` also permits [allocation](#room-from-a-source).
  All-zero bytes must represent a value, excluding e.g. `u32 in 1..`.
  An `any` parameter cannot pass for `zeroed`.
- Only a function result can be `T?`. A struct can hold a `T?` member but
  a function with T open cannot read it.
- Infer each type in `where K in any, V in any` separately. Only [facts](#facts)
  can accompany open types. A `property` uses `u32`. Equal memory layouts
  share code, including in shaders. Raw modules cannot export these functions.
- A generic struct such as [`Queue(Order)`](../src/std/collections/queues.puck)
  or `Table(Item, u32)` works in state, saves, edits and exports. Constructors
  infer types from the destination or members.

### A match as a value

`let price = match kind { worker { 3 } spear { 5 } bow { 9 } }`
takes the last expression of the selected arm. Each arm must supply one
or leave by `return`, `break` or `continue`. An arm may leave only when
the match supplies the whole statement value. Constants and shaders
exclude value matches.

### Queries

A query uses a `for` range, array, view, table or population. An optional
`where` filters steps. Its condition holds in the single-expression block.
Without a block use the element or counter. Constants and shaders exclude queries.

| Query | Result | Empty |
|---|---|---|
| `count(for b in boats where b.moored)` | `u32` up to the step limit. No block. | 0 |
| `sum(for b in boats where b.moored { b.cargo })` | Numeric sum. Prove it fits for the maximum step count. | 0 |
| `any(for b in boats where b.distress)` | Any step satisfies the test. | `false` |
| `all(for d in depths { d >= 4 })` | Every step passes. Block required. | `true` |
| `min` or `max(for b in boats { b.draft })` | Optional extremum | `none` |

### Operators and loops

Precedence from low to high is `or`, `and`, `not`, comparisons
(`== != < <= > >=`), `|`, `^`, `&`, `<< >>`, `+ -`, `* / %`, unary `- ~`.
Comparisons cannot chain. Parenthesize `and` inside `or` and mixtures of
bitwise operators with arithmetic or one another. `and`, `or` and
`if c then a else b` evaluate only the operands needed.

#### Exact width

A place is a result, argument, member, assignment target, binding, constant
element, typed vector lane or loop endpoint with a typed counter. Any scalar
integer proved to fit can enter an integer place, even in shaders. A call
keeps its declared result type. An untyped binding uses its operands’ type.

| Context outside shaders | Exact operations |
|---|---|
| Comparisons, indices, slice ends, before `else` and in places | `+ - * / % & >>`, unary `-`, `sum`, `min`, `max`, `clamp`, `abs` and `if`, nested and lane by lane, up to 128 bits |
| A [256-bit](#integers-of-256-bits) operand or place | Same operations up to 256 bits |
| Comparisons and before `else` | `+ - *` through parentheses up to 512 bits. Compare even incompatible integer types by value. |

Only the final value must fit. With `heat: u8`, `heat = max(heat - 180, 0)`
works. Handle an unproved result with `else` or get `R001`. Other operators
require operands that fit. Shaders have no exact intermediates.

Otherwise mixed integers, including branches and `min`, `max` and `clamp`,
use the operand type that holds the other’s whole range. Convert explicitly
if neither does, as with `u32` and `i32`. Shift counts accept any integer
and never select the shifted type. In a `u64` place, `1 << n` is `u64`.

- `sat` holds the result of the one operation directly inside it at the ends
  of its type: `+`, `-`, `*`, `sum`, unary `-`, `abs`, a conversion such as
  `i8(x)`, `round` or `floor`. The operands of that operation must fit.
- `wrap` cuts only its result: what stands in it is worked out exactly, as in
  any place, and the low bits stay, as many as the type of the place has, or
  else the widest integer type in it. With `small: u8`, `wrap(s + small * 100)`
  loses nothing of the product. A second `wrap` or a conversion inside cuts
  where it stands, as in `wrap(wrap(a + b) / 2)`. Shaders, vectors and `unit64`
  cut after each `+`, `-` and `*`.

#### Loops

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

`hash(x)` accepts [open types](#a-type-left-open) outside shaders and returns
a [stable `u64`](arithmetic.md#3-integers). Equal values hash alike. Structs
contribute members in order, excluding padding. `hash(x, seed)` replaces the
initial `u64` zero. Use `Sha256` for a digest.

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

#### Constant tables

- `[[u8; wide]; tall]` takes rows. A `u8` row accepts text of exactly its length.
  `cave[y][x]` reads an element even in shaders. `cave[y]` views a row of values.
- `const rails: [Rail] = [...]` infers length. `length(rails)` acts like a bare
  number. A private table can also infer type from its first element, as in
  `const all = [3, 5, 9]` of type `[i32; 3]`.
- Comprehensions nest, as in `[for y in 0..3 { [for x in 0..5 { y * x }] }]`.
  A formula, list element or whole typed constant can use a statement block.
  Its last expression on each path supplies the value. Enclosing counters are
  parameters. Standalone blocks have no value outside constants.
- Text constants like `const greeting = "hello"` and `[u8]` members in constant
  rows give views. Rows hold offsets and lengths until runtime. Number tables
  also read as views.

Two views of the same element type are equal if they have as many elements and the same bytes: `keywords[i].text == w`.
An array or a view of fixed length stands beside a view of any length too, on either side: with `stub: [u8; 32]` and
`pinned: [u8]`, `m.stub == pinned` is false where `pinned` has another length. Two known lengths that differ are refused (`R011`).
Their elements must allow [array equality](#6-arrays-and-references).

Constants can call local simulation functions and imports whose
[bodies travel](plan.md#1-products-and-their-keys). Each call allows
4,194,304 steps. A local function may take a constant table as a view, or a block, as in
`const all = total(v = primes)` and `const even = count(n = 9, that = (i) { i % 2 == 0 })`. Tables and constants may hold vectors or structs.
See [Angles](../src/std/maths/angles.puck) for a table comprehension.

#### Shader functions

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

`random sea` beside `state` declares a stateless [Philox](arithmetic.md#4-random-draws)
source of `u32` words. A draw depends on world, instance, source, block, tick
and index. Rename with `random spray from foam`, oldest name first. The oldest
name selects the stream. Sources are independent, neither saved nor shown.

| Form | Index |
|---|---|
| `next_random(sea)` | Count from zero per source per run. Skipped branches shift later draws in that run. |
| `random_at(sea, j)` | Prove `j` in `0..=4294967295`. Skipped draws leave other indices unchanged. |
| `random land timeless` | Only `random_at(land, j)` with any `u64` index. Ignore block and tick. |

Use one access form per source. Draw only in `begin`, `tick` and [scripts](#scripts).
Pass drawn words into functions. The checker follows `let` bindings and checks
affine indices over `for` counters for overlap within a block and repetition
across iterations, ignoring conditions. Thus `4 * i` and `4 * i + 1` are disjoint,
but `i` and `i + 1` can collide. Integer block parameters act as counters.
The caller must keep them distinct and prevent repeats for other index forms.

Indices `4 * x + k` with `k` in `0..4` share one four-word block. So do four
successive `next_random` draws before a loop or branch. Other draws cost one block each.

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
read as `map[y][x]`.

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

**Identity.** IDs start as `none`. Only `add` and iteration supply live IDs.
They compare, persist and refer to one member of one population in one world.
A removed ID never resolves again, even in a reused slot. A slot retires
after 2³² − 1 members. `id.slot` indexes a parallel array of the same capacity.
Another module writes `Pond.fish.Id`. Questions clear IDs. Answers and world
exports exclude them.

**Order.** Add at the lowest free slot. Visit original members still alive at
their turn, in slot order. Additions during iteration wait for another loop.
Traversal scans a word per 64 slots plus live members. A loop that adds members
records initial IDs. `if let sheep = shown(flock[n])` samples slot `n` in a pass.
Only the same occupant interpolates across ticks.

**Access.** Pass `of: flock` to read or `of: &flock` to write. A read-only call
preserves member references. Removal invalidates all such references (`E014`).
A block cannot add to or remove from a population passed to its call.
Members containing arrays stay in place. `add(Unit(side = 1))` constructs one
there and `add(other)` copies one. `for` and `if let` read in place, with `&`
for writes. A call through the owning module’s input also ends these borrows.

**Storage.** Limit each population to 131,072 members. Members cannot hold views.

| Location | Rules |
|---|---|
| Field of state | Members may run [scripts](#scripts). |
| Struct in state | Each `camps[i].army` has its own IDs of type `Camp.army.Id` (qualified as `Kinds.Camp.army.Id`). Pass `&Camp` or `&Camp.army`. Reset with `Camp()`. Identity prevents copying the whole struct. Member scripts may take IDs. |
| Inside a member | Each ship owns its crew. Crew members cannot run scripts or hold another population. IDs expire with the ship. |
| `var units: [Unit; ..=8]` | Empty on the stack. Its ID type ends with the block. No scripts or nested populations. |

**Tests.** `property(of: flock, id: flock.Id)` draws members and an ID.
Use `of: &flock` to write. In failures `none` marks a vacant slot and
`id = 1` names its first occupant at slot 1.

**Migration.** Rename with `from`, resize or change the element. Shrinking past
a live slot fails. `migrate` sees carried members and can add, remove or borrow
as in `tick`. Move a population whole with `camp.army = old.army` to keep IDs.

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
immediately and persist. See [execution order](plan.md#4-one-tick-in-order).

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

#### Start and stop

Each script has one active run per receiver. Start or restart it in `begin`,
`tick`, another script or through `own.knock(at = 2)` with `own: &State`.
Prove parameter facts at each start. They hold until the first `wait`.
A pending start that violates an edited `where` does not run.

After `tick`, even on early return, due scripts run in declaration order.
A start marks the script for its next turn, this tick if still ahead.
`knock.stop()` cancels it. `return` ends it from within. Except for population
members, a script cannot start or stop itself, even indirectly.

| Read | Meaning |
|---|---|
| `knock.running` | Active, including while suspended. |
| `knock.ticks_left` | Ticks until resumption, otherwise zero. Functions can read only `running` of these two. Passes use `shown` for both. |
| `knock.answer` | For a result script, `none` until return. The result lasts until restart or stop. Every path must return a value. See [exports](#ports). |

#### Wait and interrupt

A script allows 254 `wait` statements. Only that script suspends. Resume in
the same branch and iteration without repeating earlier tests.

- `wait n` resumes after at least one tick. Prove `n >= 1`. `wait n seconds`
  rounds fractional durations to the nearest tick, minimum one. Examples use 60 Hz.
- `wait until c` first tests next tick and retries each tick.
- `until c { ... } else { ... }` tests on entry and every tick suspended inside,
  outermost first. When true, leave even nested loops and run only that
  guard’s optional `else` immediately. Normal completion skips it. Locals
  inside the block expire before `else`. `until 3 seconds` or `until 3 ticks`
  sets a deadline. While waiting inside, `ticks_left` is 1.
- Only scripts allow `until` and `wait`. Never wait inside a called function,
  a passed block, a population loop, a value match or a binding’s `else`.
  A `while` where every path waits needs no `bound`. Otherwise count iterations
  per tick.

#### Scripts on members

A first parameter `car: &Car` gives each car a script. Start, stop or inspect
it on the receiver, as in `cars[i].ride(to = 1)` or `car.ride.ticks_left`.
Array order determines execution. Each receiver draws its own random words.
Replacing a struct stops its scripts. A copy resumes at the copied position.
Keep these structs in arrays or populations of their module, outside optionals,
enums, cross-world values and arrays inside members.

- In a [population](#populations), `script graze(id: flock.Id, sheep: &Sheep, ...)`
  may take an implicit ID before the receiver if all such sheep belong to
  `flock`. Call `flock[id].graze(bites = 3)` without `else`. Missing members
  ignore starts and stops, report `false` for `running` and zero ticks left.
- Visit members due at the start of the group and still due at their turn,
  in slot order. New members and newly due scripts start next tick.
  Timed waits share an earliest deadline per 64 slots. Conditions run every tick.
- A script may start itself on another member. If the ID resolves to itself,
  restart next tick after running to the next wait. Removing its own member
  lets it finish or reach that wait without further member access, then stops it.

#### Saved state and edits

The due tick, wait position and locals needed later are saved, hashed and
replayed. Timed waits need no writes. Declare types for locals used after
a wait, including guard operands. Views and references cannot survive.
Counters infer ranges from constants, typed locals or state fields. Otherwise
declare their type. After a wait rely on declared local ranges and discard
earlier state proofs.

Wait identity uses text without numbers, occurrence and count among identical
texts. Changing duration or rate preserves an existing deadline. Losing a wait
or needing another saved local stops the script. `puckc run` reports the stop.
Player plans require explicit migration such as `migrate { knock.stop() }`
(`LAY07`). See [exported scripts](#ports) for pending questions.

### Ports

A world writes only its own state. A `port` connects an input to another
world’s export. [Run the worlds together](../bootstrap/Compiler/README.md#playing-worlds).

#### Read a field

`export level = Tide.level` requires `export state`. Bind `port sea from tide.level`
to `input sea: fixed64?`. Read the last completed tick strictly before this
instant. Different rates can repeat or skip samples. Until delivery and while
the source is [stopped](plan.md#a-tick-that-fails), the input is `none`.

Export numbers, vectors, booleans, enums, structs of these or fixed arrays.
An array must be a field of its own. Both worlds declare its length. Unwrapping
`input heights: [fixed64; 4]?` gives a read-only view. The receiving world
pays for the array in its CPU [budget](budget.md).

#### Ask a function

`export cast = Tide.cast` exposes a function taking `&State` first.
Bind `port net from tide.cast` to `input net: Tide.cast`.

```puck
tick {
  if let caught = net.answer { hold = sat(hold + caught) }
  if lowered and net.ask(size = 20) { casts = wrap(casts + 1) }
}
```

| Member | Meaning |
|---|---|
| `net.ask(...)` | Name the remaining arguments. Returns `false` without sending if already waiting. |
| `net.waits` | One outstanding question. |
| `net.question` | Last question sent. |
| `net.answer` | Present only on arrival. For a `Card?` result unwrap twice to distinguish refusal from no delivery. |

One port can ask for a function in a world. An array like `[Tide.cast; 40]`
gives each slot an independent question. The receiver assigns each slot a
lasting number in `asker in 0..160`. Local calls treat it as `u32`.
Size the range for all known slots. Excess askers wait. In tests use
`stack(Tide.cast)` passed by reference or `stack([Tide.cast; 40])` passed directly.

The deciding world processes arrivals once before its modules tick, in a
freshly drawn order. An immediate answer at equal rates arrives two ticks
after sending. Never assume a fixed delay. Questions wait for absent or
stopped worlds. Decided answers still arrive. Worlds save and recover together
at one instant. See [port records](input.md#5-ports).

#### Ask a script or start a world

An exported script answers on return. Only other worlds may start it,
except in tests with `own.carry(who = 0, to = 3)` and `own.carry.answer`.
It serves one asker at a time. A draw selects the next. Without `asker` only
one slot can ask. Losing the current wait in an edit restarts the same
question and keeps earlier writes.

`port duels from new duel.play` starts a separate world per question.
Its exported function or script answers in its last tick. The caller waits
for capacity (time, memory and world slots), then for the answer. Each child
has its own state and [random sources](#random-draws). The same seed starts
the same worlds. Children save with their caller. A failed tick leaves
the question open until an edit resumes the world.

A child can read its parent’s fields and start children of its own. It must
return its answer to the parent instead of asking back. The child world
definition never runs independently or binds through a port without `new`.
See [the hall](../cases/hall.puck).

#### Transfer and edits

To ask another instance of the same world, name a local function in
`input beyond: [enter; room]`. As in [meadow](../worlds/meadow/meadow.puck),
send the member, freeze it while waiting and remove it only on acceptance.
Both worlds hold it between decision and delivery. See [transfer limits](input.md#handing-a-thing-over).

Change an export and its users together. Incompatible edits leave all worlds
on the current plans. Otherwise decided answers arrive before all worlds
switch between ticks. Read changed fields from the next tick. A changed
signature withdraws undecided questions without an answer and clears `waits`.
Rename with `export fish = Tide.cast from cast` to preserve asker numbers.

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
members at their defaults. For `stack([u64; length(items)])` the frame
reserves the proved maximum and clears only the requested length.
Use state element types in simulation. `stack(Cursor)` gives a struct
in place. Pass it as `&cursor`.
Raw `view_from_pointer([T], p, n)` and its writable form check the byte count.
The caller guarantees address, alignment, contents and lifetime.
`address(v)` recovers the address. On integer views `load` and `store`
access unaligned little-endian bytes at the start as integers, integer
vectors, enums or flag sets.

### Room from a source

In node code `room([T; n], &source)` returns a writable zero-filled view.
Use `if let` or `else` for allocation failure or a size over 2³² − 1 bytes.
T must admit all-zero bytes and contain no views. Struct defaults do not apply.

- `room([T; n], &source, old)` resizes a writable allocation from the same
  source. It keeps the common prefix and zeros new elements. Use the returned
  view because storage may move. Failure preserves `old`. Zero length frees it.
- The caller tracks lifetime. Closing an arena or resetting below an allocation
  invalidates its views. Tests can use an arena over a stack buffer.
- Any module may use a supplied [`Memory.Source`](../src/std/memory/memory.puck).
  Only raw modules can build one from two function addresses and context.
  Worlds cannot allocate this way or store views in state.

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
- `wrap` and `sat` establish no relations. A `for` counter retains its
  original bounds only inside the loop.

Bind references and fixed-length views only as parameters or inferred `let`
bindings. A view can lie in a struct, and that struct in what another view
shows, as deep as you like: `struct Level { rest: [u8] }` and
`struct Room { levels: &[Level] }`. Views cannot occur in state, inputs,
cells or foreign calls. [Constant text](#constant-tables) uses offsets.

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

Use a `bool` function body. Each condition on its own line must hold.
`return condition` tests and exits. Reaching the end succeeds. A bare
`return` on failure, as in `let h = half(x = x) else { return }`, fails.
Continue a line inside brackets or before `and` or `or`.

`stack(State)` and `stack(Keys.State)` initialize local and owner state.
Initialization
runs `begin` with inputs at rest unless it reads an owner or the example
calls it explicitly. Call only this module’s `begin` and `tick`, passing
`own` first and every owner input read. Omitted seat inputs are at rest.
Number inputs read by these calls need defaults. Calls may reach concrete
modules in the same sources, node code among them. They exclude the host,
the functions of a library, cells, `unbounded` loops and optional CPU
instructions (`X002`). A call through an address runs the function that lies
there. A test that reaches the host, a library or an interface in another
module or through an address ends there and fails.

`property` draws numbers, vectors, booleans, enums, structs, their optionals,
read-only views and [populations](#populations). It tries 400 repeatable cases
plus edges for a single number. It covers a finite domain when at most 400
inputs or an estimated 2³⁰ interpreter steps suffice, using the first four
cases to estimate cost. Enum variants have equal weight. Variable views use
short lengths, lengths near named constants up to 39 or a previous view’s length.

Tests run isolated native code, including both applicable [targets](abi.md#1-the-puck-abi).
Failures replay in the interpreter. Ten seconds of CPU time without completion
fails a block.

`check` runs tests. `build`, `compose` and `link` only check them.
`plant` mutates constants and functions individually, skipping private helpers
used only in tests. Distinguish uncovered functions and observable changes
from mutations with no witness or only witnesses outside the stated property.
`serve` and `run` try affected cases after publication. With `--ticks`,
`run` tries them at the end and exits with 1 if one fails.
Errors confined to documentation, examples, properties or `workload` blocks leave
products and build keys unchanged and allow live updates.

### What a function usually gets

`workload [name](parameters) { ... }` describes real calls for
[time estimates](budget.md#2-the-plans-budget-section). A seeded generator
draws integers, fixed-point numbers, vectors and booleans uniformly in range,
each parameter and lane independently.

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
  than half its draws fails.
- Each block is timed alone. A function with more than one block must name each.
- A block is a claim about real calls: the law `usual/records` checks it against
  the worlds’ [recorded calls](budget.md#2-the-plans-budget-section). A block whose comment begins
  `Gallery model, not recorded` names the gallery code it rests on instead, and is held by reading.

## Diagnostics

Only [`fix` edits](words.md#messages) apply automatically. With `--fix --json`
each line describes one remaining diagnostic. `also` groups references to a
missing name. Fixing it can expose dependent errors. The composer preserves
format codes. See [cases and explanations](../cases/README.md) for checked
diagnostics and Markdown examples.
