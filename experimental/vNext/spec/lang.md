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

### Passes

Only the first graphics pass in each module may set `clear`.
See [frame §§3–4](frame.md#3-what-a-shader-reads) for draw order,
coordinates, depth and blending.

- A vertex takes `i: vertex_index` and optionally `n: instance_index`.
  Return `position` or a tuple such as `(position, ink: float32x3, cell: u32)`.
  The fragment inputs match the extra outputs by name, order and type.
  Floats interpolate in perspective. Integers come from the first vertex.
- A fragment returns `color0`, uses `discard` to skip the pixel or,
  with `depth`, returns `(color0, position)` to move depth farther away.
  Both stages see `screen_size` in pixels as `float32x2`.
- Draw opaque passes first, then blended passes far to near.
  `blend = over` expects premultiplied colour. `blend = add` sums colours.

`shown(field)` reads local state snapshots, including members and proved
indices. Fixed lanes become `float32`, booleans stay boolean, and integers
and sets through 32 bits become `i32` or `u32` by signedness.
`let w = shown(walls[n])` names a struct, whose members are read where
they are used. A constant or an element of a table is shown the same way,
and needs no `shown` where a shader has its type; a table has at most 256.
For matching `fixed64` scalars or vectors, `shown(pos - eye)` subtracts
before conversion. Compare `shown_before` and `shown_now` on occupant IDs
to avoid interpolating across slot reuse.

An enum or `T?` and everything it holds come from the same tick, by
default the latest. Use `match` or `if let` on the shown field.
Bound members follow the same type conversions.

## 2. Migration

`check` accepts a draft without a predecessor. Compose into the previous
output directory to check `old` against its plan and layout.
Rename a field with `level: fixed64 = 0 from height` and drop one with `retired total`.
A name taken again is the same field again ([lineage](layout.md#5-field-identity-and-lineage)).
A `migrate` block runs once, at the change of layout that brings it into a running world.
The [plan](plan.md#6-migration-programs) remembers it by its tokens, and `F004` says when it does not run.
Leave it standing until every save that matters has gone through it. Without it an older save
comes across by what is derived, and nothing says so. A new world begins at its defaults.

Read previous state through `old`. It runs over the [derived values](layout.md#7-zeroing-and-what-migrations-derive),
so assign what you work out anew, as in `area = old.w * old.h`, and what nothing derives (`A002`).
The rest keeps its derived value or its default. Assign a field without arrays at most once, and
write array elements in place. Match old enums by their old names.

`puckc run` also takes a narrower range and a shorter array, and says what it held or cut. For a world
that others play, `compose` asks for a migrate that says it.

A new unit alone changes no layout, so it takes a new name: `cm: fixed64 = 0 from m` with `cm = old.m * 100`.

## 3. Ports

All inputs bound to `seat pad` agree on one record type. Use a state
struct without arrays and with all zeros at rest, or an array of optional
records for several players. See [device mappings](input.md#7-device-events).

`export drive = pad` publishes a seat. Another world binds
`port link from Pilot.drive` like a seat. Samples take the latest
completed export, at least one tick late. See [port state and runtime limits](input.md#5-ports).

## 4. Values and control

### Types and literals

Use `bool`, [integers](arithmetic.md#3-integers), [fixed point](arithmetic.md#2-fixed-point),
structs, enums and sets. Float code adds `float32`. Append `x2`, `x3` or `x4`
for vectors. Parentheses group expressions and form vectors. Brackets
form arrays, including `[x]` for one element.

A type suffix (`0.1fixed64`) leaves the literal exact. A conversion
(`fixed64(0.1)`) rounds. Otherwise the other operand
or destination (including a parameter or result) supplies the type.
It propagates through `+ - *`, `min`, `max`, `clamp`, `if` arms and vector
lanes within the expression. In a product expected to give `fixed64`,
a literal or a whole number paired with `unit64` takes `fixed64`, so `0.5 * u` beside a
`fixed64` is one, as in `q > 0.5 * u`. So is a decimal beside a whole number, as in `n * 0.5`.
Where a fixed-point number is expected, a whole number whose range the type holds converts
implicitly, for nothing is rounded: a result, an argument, a field, an arm of `if`, a lane.
For `fixed64` that is every whole number up to 32 bits. `float32` and shaders convert explicitly.
A quotient of whole numbers does too (`T001`), for it has dropped its remainder. Of bare
numbers only one with a remainder is refused: `8 / 2` is 4, and `7 / 2` is written `7.0 / 2` or `3.5`.
Without context, whole numbers default to `i32`. Decimals and vectors need a type.

What bare whole numbers make is a number, the same wherever it stands: `7 << 45` is
246290604621824 and `1 - 2` is -1. Only a type that it goes into or meets has to hold it.
What `~`, `wrap` and `sat` make depends on a type, so one number in them has to have one:
`~0u32`, `wrap(5u8 - 6)`.

### Ranges

A whole or fixed field, member, array element, parameter, result or local
can have constant bounds. `speed: fixed64x3 in -300..=300` bounds each lane.
In types, loops and slices, `a..b` excludes `b` and `a..=b` includes it.
Omitted type bounds use the lane limits. Ranges must be nonempty.

Each read carries its declared bounds. Prove writes, arguments and returns
after [rounding](arithmetic.md#1-notation) or handle failure with §11's `else`.
Read-only views accept tighter element bounds.
A whole number as a result may be bounded by a parameter of its type, as in
`fn floor_modulo(a: T, b: T in 1..) -> T in 0..b`, and a `u64` also by a view's length.
For `u64 in 0..length(items)?`, a present result indexes the caller's view.
Writable views and references require identical bounds. Atomics, `load` and
`store` use unrestricted words. Raw and foreign code must maintain bounds.

Prove the inputs to fixed `sqrt`
nonnegative, divisors nonzero, shifts valid and integer results in range.
A comparison, an index and an end of a slice work whole numbers out as they are, in up to
128 bits and whatever their types: `gold + price > 100`, `v[i - 1]`, `level + 300 > x` with a
`u8` and, with a `u32`, `if i < length(v)` need no proof that a sum fits and no conversion. Only
what takes a number has to hold it. A shader has no wider numbers and proves each sum.
`wrap` covers its expression, `sat` one integer operation. At the signed
minimum, `sat(-x)` and `sat(abs(x))` give the maximum and `wrap` the minimum. Only `unit64`
also accepts wrapping fixed sums and differences.

#### What is always proved

Every compiler proves at least what follows, so a range can be worked out by hand.
It is a lowest and a highest number, and may leave out zero.

| Code | Its range |
|---|---|
| number | itself |
| name | that of the value it was last given, or its declared one |
| field, element, result of a call | the declared one, else the type's; a result bounded by a parameter ends where what the call gives for it does |
| `a + b`, `a - b`, `a * b`, `a << n`, `a >> n`, `a / b` | from the least to the greatest of what the four pairs of ends give |
| `a / b`, with zero left out between `b`'s ends | for whole numbers no farther from zero than `a`, and from zero where neither is negative; for fixed ones the type's |
| `a % b` | on `a`'s side of zero, no farther than `a` and nearer than `b`'s farther end |
| `a & b` | from zero to the highest end of the side that is never negative, the lower one of two |
| `a \| b`, `a ^ b`, neither negative | from zero to the least 2ⁿ − 1 that is no less than either |
| `min`, `max`, `clamp(x, a, b)` | end by end for two or more, `clamp` as `min(max(x, a), b)` |
| `abs(a)` | how far `a` may lie from zero |
| `if c then a else b` | from the lower lowest to the higher highest end, each read where `c` says so |
| conversion, `floor`, `round`, `raw` | what the two ends become |
| `wrap`, `sat` | as without it where that fits, else the type's, or the ends held at the type's |
| `x * x` | also never below zero, for a name `x`, or in a fixed formula for any `x` of names, numbers, `+ - *`, `abs`, `min`, `max` and `clamp` |
| `a + (b - a) * t`, fixed, with `a` a name and `t` in `0..=1` | from the lower lowest to the higher highest end of `a` and `b` |

Anything else has its type's range. A fixed formula is exact until a name takes it,
which rounds its ends ([arithmetic §2](arithmetic.md)). A vector has one range for all lanes.

- Where `a < b` holds, a name `a` lies below the highest end of `b`, and a name `b`
  above the lowest of `a`. The other comparisons teach likewise, and `==` gives each
  the range of the other. `!=` takes one number off an end, or leaves out zero.
  `and` teaches both sides where it holds, `or` where it does not, and `not` the reverse.
- Where `b <= a` holds of two names of an unsigned type, `a - b` is not below zero, as in
  `if price <= gold { gold = gold - price }`, and at least 1 where `b < a`.
- Where `a - b` or `abs(a - b)` of two names is compared, that difference lies there from then
  on, turned round too: after `if abs(b - a) > r { return false }`, `b - a` is no farther from
  zero than `r`. Of two vectors this is known once it is for each of their lanes.
  [§11](#11-views) says what else is known of two names.
- A condition holds in its branch, in the body of its `while`, and after an `if`
  whose other way leaves. In `for i in a..b`, `i` lies from the lowest end of `a` to
  below the highest of `b`.
- Assigning a name ends what was known of it. So does a loop that assigns it, from its
  start on. Where two ways meet, what both know remains.
- A number in memory is known like a name, as `own.coins` or `v[i]`, where it is
  written the same way again. That ends where something may write there: a store to the
  same place or through another reference or view, a call that is given something to write,
  and a change of `i`. A store to another member ends nothing. In a raw module other
  threads may write, and nothing is known.
- Where no number is left, no run comes, and all is proved.

A compiler may prove more. It then accepts more or makes faster code, and never refuses
what a weaker one accepts: a refusal says that something is not proved, or follows from the
rules above, and never from what else a compiler found. What one has accepted
every later one accepts; `front/accepted` keeps [a record](accepted.txt).

This one also bounds a fixed formula as a polynomial in its names, so it proves
`t * t * (3 - t * 2)`, `a * (1 - t) + b * t` and other curves and mixes for `t` in `0..=1`,
where the rules above give a wider range. Reads of one place in memory count as one name
until something may have written there: `own.t * (1 - own.t)`. Where nothing proves a range, write
[`clamp(...)`](#built-ins). A limit that a compiler proves idle costs nothing.

### Bindings and calls

Module declarations are visible throughout their module. Names are distinct.
A function cannot read state fields or inputs by name and may reuse their names locally.
A tick, migration or pass reserves them.

- `let` binds once. `var` allows reassignment. Supply a type or initial value.
  Every path must assign before reading. `let (s, c) = pair` evaluates once
  and binds lanes or members in order. Use `_` to skip one.
  Use every result. Where none is wanted write `let _ = f()`.
- Name struct members and call arguments in declaration order. `positional fn`
  and variadic foreign functions take unnamed arguments. Built-ins are
  positional except `swap_if`, `add_carry`, `sub_borrow`, `cpuid` and SHA steps.
  A type argument always comes first and takes no name.
- Functions return values with `return`. A final call can end a statement
  block. Stage blocks end with their value. Recursion is forbidden.

### Functions for several types

`where` makes a function for each type of a group, and a call chooses one:

```puck
fn ceil_divide(a: T, b: T in 1..) -> T where T in whole {
  let q = a / b
  return if a % b > 0 then wrap(q + 1) else q
}
```

| Group | Types |
|---|---|
| `unsigned` | `u8`, `u16`, `u32`, `u64`, `u128` |
| `whole` | these and `i8` to `i128` |
| `fraction` | `fixed64`, `unit64`, `float32` |
| `where T in u32, u64` | the types listed |

The function is checked for every type where it is written. A problem names the
types it occurs for. `fraction` excludes `float32` when a parameter of type `T`
has a range, since ranges prove nothing of a float.

A call takes the type that its typed arguments and the place of its result allow
together. In `x & low_mask(count = 5) == 0` that place is beside `x`, whose type
it takes as a bare number does. Bare numbers are checked against it afterwards. When several types
remain, give one number its type, as in `ceil_divide(a = 10u32, b = 4)`.

In such a function `T`, `Tx2`, `Tx3` and `Tx4` are types and `T(x)` converts.
`bits(T)` is the type's width as a bare number, also in a range. `unsigned(T)`
and `signed(T)` have the same width, `wide(T)` twice the width. `unit(T)` is
`unit64` for `fixed64` and `unit64`, and `float32` for itself. These also convert,
as in `wide(T)(a) * wide(T)(b)`, and form vectors, as in `unit(T)x2`.

Only the versions that are called become machine code. Its `every` is tried for each type but `float32`.

An exported one is called as any other, `Numbers.ceil_divide(a = x, b = 4)`. Its
code goes into the caller's, so its parameters and result may also have types
that cross no module boundary, such as `u128`. A module whose own code stays
behind its interface cannot export one (`T040`): a raw module, one that implements
an interface, and one that calls a module of these kinds.

### Operators and loops

Precedence from low to high is `or`, `and`, `not`, comparisons
(`== != < <= > >=`), `|`, `^`, `&`, `<< >>`, `+ -`, `* / %`, unary `- ~`.
Comparisons cannot chain. Parenthesize `and` inside `or` and mixtures of
bitwise operators with arithmetic or one another. `and`, `or` and
`if c then a else b` evaluate only the operands needed.

`for i in a..b` counts upward in the endpoints’ type. Bare whole endpoints
give `u32`, or `i32` if either is negative. An explicit counter type overrides
this. `while c bound N` tests before each iteration.

`bound N` limits a loop to N iterations (at most 2³² − 1). A counted loop
can omit it for a proved maximum of 2²⁰ iterations, or up to 2³² − 1
when ending at `length(view)`. Excess work faults before a counted loop
starts or when a while would continue. A bound can instead specify an
exit, `bound 64 else { return none }`. Its `break` or `continue` targets
the enclosing loop. Only node code permits `while c unbounded`.

### Built-ins

Type names convert values. See [arithmetic](arithmetic.md) for numeric
operations, including [`unit_vector`](arithmetic.md#vectors).
Spell the wide operations `mul_wide`, `add_carry` and `sub_borrow`. The last
two take `a`, `b` and a boolean `carry` or `borrow`. They return `sum` and
`carry` or `difference` and `borrow`.

`clamp(x)` uses the destination’s inclusive lane bounds, including a
parameter, result or conversion target. Without a narrower range, an
integer type supplies its limits. A result bounded by a parameter or
view length requires proof that the range is nonempty.

Constants can call local simulation functions and imports whose
[bodies travel](plan.md#1-products-and-their-keys). Each call allows
4,194,304 steps. Tables and constants may hold vectors or structs.
See [Angles](../src/std/angles.puck) for a table comprehension.

In a tick, `next(sea)` advances a [stream](arithmetic.md#4-streams) once
and returns a `u32`. Declare each as a state or struct field without a
default. Streams cannot occur in collections, pass by value or be shown.

Shader functions work lane by lane. `sqrt` gives zero below zero.
`fract`, `smoothstep(from, to, x)`, `pow(x, y)` for nonnegative `x`, `exp`,
`shade_sin`, `shade_cos` and `shade_angle` use device rounding. Angles are
in turns. Saturating `floor` and `round` yield `i32` or `u32`.

A fixed function’s float form follows it immediately, keeping function
and parameter names and replacing fixed types with floats. Shaders select
the float form, ticks, examples and constants the fixed form. Inside a
function, distinguishing arguments decide, then the expected result.

## 5. Node and stub code

Only a `raw module` may use a `ptr` expression, including implicit conversions
from a reference or `Host`. This covers address arithmetic, memory operations
on addresses, `address`, `cell`, `claim`, `foreign` and implementing a
`platform` interface. [Views](#11-views) work in either kind of module.

The entry’s `takes` list admits every other raw module, including indirect
imports and platform implementations. It covers all nodes using that entry.
Omitting it admits no others. Worlds admit none.

### Memory and processors

- `ptr` converts to and from `u64`. `null` is zero. `stack(64)` gives a zeroed
  local buffer (1 MiB maximum per buffer). On x86-64 the entire frame,
  including saved registers, return address and outgoing slots, must fit
  a signed 32-bit byte count.
- `Seat(p)` names the struct at address `p`, possibly with pointer members.
  `address(w.name)` locates a member. `size(Seat)` gives the byte size of
  a type or place by [layout](layout.md#2-sizes-and-alignment).
  See [data cells](abi.md#7-the-data-import-cell) for `cell context`.
- `exchange(u64, p, x)`, `add(u32, p, x)` and
  `swap_if(u64, at = p, expected = e, value = x)` follow
  [PIR atomic rules](pir.md#34-words-that-threads-share).
- `u32x4` loads and stores transfer 16 bytes, low lane first, at any
  address. Operators and `bswap` run by lane.
- CPU `u64x4` permits loads, stores, addition, XOR, AND, OR, constant
  shifts, lane permutations, scalar broadcast, integer conversions,
  `clamp` and multiplication with both inputs proved below 2³² per lane.
  Calls passing or returning it must inline.
- Follow the [feature checks](pir.md#36-steps-not-every-processor-has)
  for `cpuid`, `xcr0` and the SHA steps, and the
  [HostTable check](abi.md#5-the-hosttable-v1) before host calls.
  `layout(Pads.Stick)` gives the seat layout hash as `[u8; 32]`.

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

`[T; N]` in state holds N values, including structs and nested arrays.
Arrays and structs containing them stay in place.

- Use member defaults, otherwise zero. A range excluding zero needs a
  valid default. Struct construction may omit defaulted members.
  State may omit the initializer when all members have defaults.
  Stack storage requires zero-compatible types.
- For elements without arrays, a table initializer supplies elements
  in order, in state and as a struct's member. Supply all N unless all members have defaults. See
  [enum defaults](#10-exports-enums-and-sets).
- Whole assignment copies like-typed arrays, fixed-length views and
  structs containing arrays, including through references. Embedded
  views and streams prevent copying. Equality also excludes floats,
  vectors, addresses and padding gaps.

A parameter `w: &World` refers to a struct in memory. Each access to
`w.count` reads or writes that memory. A tick may pass a state struct by reference
if it lies in an array (`&cars[i]`) or contains one. Other state structs
pass by value. References in raw modules require node effect.

Across module boundaries use `&Seat` for an exported struct and `ptr`
for a private one, including the module’s own `&State`.
See [owner calls](#8-worlds) and [lifetimes](#proofs-and-lifetimes).

## 7. Nodes

A [node](../src/node/scheduler.puck) declares `os` (`windows` or `linux`),
an `entry` instance exporting [`run`](abi.md#entry-points), and instances
without inputs, ticks or passes. The second parameter of `run` may be
`&State`. `worlds` limits concurrent worlds and `retiring` limits plans
retiring together. Declare [pools](budget.md#5-node-pools-and-admission)
for code, gpu, scratch, staging and worlds.

## 8. Worlds

Worlds and nodes share a namespace. A world declares a rate dividing
50,400, seats, instances and a [budget](budget.md). Bind inputs by name.
Give repeated instances distinct names, as in `left: Lift(lever = pad)`.
Rename with `from` to preserve state. Removing an instance drops its state.

`begin` and `tick` see state, inputs and constants. Writes take effect
immediately and persist. [Plan §4](plan.md#4-one-tick-in-order) defines
instance order and which instances begin.

An [owner input](author.md#give-the-ferry-a-key) such as `input keys: Keys`
binds an earlier instance and imports its module. Only the owner writes
its state. `export state` permits direct reads, and `shown(keys.key)`
in a pass.

A number input such as `input speed: fixed64 in 0..=10 = 1.5` is given by the world, as in
`fast: Lift(keys = Keys, speed = 3)`: a literal or a constant that a module exports. Without `=` each
instance has to be given one. It is a number, a vector, a bool or an enum whose names hold nothing.
`begin`, `tick` and a pass read it like a constant, and a function takes it as a parameter.
The module is checked once, for the whole range. So no length, range or constant goes by it:
take the most there can be, and `input count: u32 in 0..=12 = 6`. It is no state. Another number takes
effect with the next plan, and what `begin` made of the old one stays.

- Calling through an instance supplies the first `&State` argument
  implicitly. The call runs immediately and cannot return a view.
  Functions can take instances as parameters.
- In the owner’s tick, a call taking `&state` stands alone as a statement,
  `if` condition or entire binding or assignment value. Fields are written
  before the call and reread afterwards. Prior field proofs expire on
  every exit, including `else`.

## 9. Interfaces

Import a declared interface by name. A module names it after `implements`.
See [Os](../src/os/os.puck) for a platform contract and
[plan §1](plan.md#1-products-and-their-keys) for binding.
Neither side exports types or constants. Interface signatures exclude structs
and enums. Functions default to node effect. A `pure` implementation may use
scratch. Floats require a float in the signature.

## 10. Exports, enums and sets

`export` exposes a function, constant, struct, enum or set to importers.
Qualify names with the defining module. Identically named types in two modules
remain distinct. Export dependent types too. Function boundaries admit numbers,
vectors, booleans, addresses, enums, structs of those without arrays,
struct references and §11 views.

An unnumbered enum has 1 to 256 names. In `enum At { shelf deck(u8 in 0..4) }`,
`.shelf` holds nothing and `.deck(3)` holds one number. Qualify with
`At.shelf` where the type is unknown. A name may hold a number, vector,
boolean, enum or struct of these without arrays. Equality compares both
name and value. Enums have no ordering.

`match` covers every name with no `else`. Arms use bare names.
An arm may list several names or bind one name’s value as a copy,
as in `deck(d)`. See [references into enums](#proofs-and-lifetimes).

An enum in state needs an initial name, including in struct members.
One initializer fills nested arrays (`rows: [[At; 4]; 2] = .shelf`).
`slot(u8 in 0..4) from deck` retains the value. `shelf from deck()`
discards it. Keep the parentheses in later edits. Supply a default for
old saves when adding a value, as in `shelf(u8 = 5)`. See
[migration by name](layout.md#7-zeroing-and-what-migrations-derive).

Only explicitly numbered enums (`enum Exit: u32 { good = 0 refused = 1 }`)
convert to and from integers of their declared type (signed or unsigned,
8 to 64 bits). `Exit(n)` returns `none` for an unnamed number.
Use the integer in structs filled by the OS or a driver.

`set Use: u32 { read = 1 write = 2 }` names bits, admits every underlying
number, converts both ways and supports `| & ^ ~` within the same type.
`retired execute = 4` reserves a removed bit.

## 11. Views

### Access

`[T]` reads elements. `&[T]` also writes and passes as either kind.
Read-only access extends to nested views. Parameters `[T; N]` and
`&[T; N]` require exactly N elements, proved or checked. A known length
can pass to an unsized view. `length(v)` counts elements as `u64`.
`size(v)` counts bytes, at most 2³² − 1.

Slice a table or array with `v[..]`, `v[a..b]`, `v[a..=b]` or `v[a..]`.
Write zero for a prefix. Indices and ends are whole numbers, proved
or checked not to be below zero. A slice reads unless a writable view is requested.
`&v[..]` requests writing explicitly. `&v[i]` refers to a struct element.
Overlapping views observe writes in statement order.

`stack([T; N])` gives zeroed writable storage up to 1 MiB per buffer.
Use state element types in simulation. `stack(Cursor)` gives a struct
reference. Raw `claim([T], p, n)` and its writable form check the byte
count. The caller guarantees address, alignment, contents and lifetime.
`address(v)` recovers the address. On integer views `load` and `store`
access unaligned little-endian bytes at the start as integers, integer
vectors, enums or sets.

### Failure

Prove each access or end the binding or assignment with `else`.
After what always has a value, as a sum of `fixed64`, an `else` is refused.
The first failed access, `claim` or optional call enters that block,
which must leave by `return`, `break` or `continue`. Success establishes
the checks for subsequent statements. Call statements, returns,
conditions and operands behind `and`, `or` or `then` require proof.

Before an `else` a sum, a difference or a product of whole numbers is worked out
as it is, as [in a comparison](#what-is-always-proved). The block is entered where the
type of its numbers does not hold the whole: `gold = gold + found - spent else { return }`.
In a fixed formula, as `half * (a + b)`, it is entered where a `fixed64` does not hold the sum.
Then nothing is assigned. Each number of a vector still requires proof.

- A function returning `T?` gives a value or `none`. T may be a scalar,
  vector, view, enum or struct without arrays. Another optional function
  may return the call directly.
- State, structs, arrays, parameters and variables can hold `T?` for
  [enum payload types](#10-exports-enums-and-sets). It defaults to `none`.
  Assign a value or `none` and test absence with `== none`.
- `if let x = v[i]` binds only on success, with an optional `else` block.
  Stored optionals and optional calls work the same way. In a binding,
  assignment or return, `find(k = a) else find(k = b) else 0` tries each
  alternative only if the preceding one gave no value.

### Proofs and lifetimes

In addition to [ranges](#ranges), the checker tracks `a + k <= b` between
names of whole numbers, including lengths of named views. A conversion that
keeps the value keeps the name: `if i < length(v)` proves `v[i]`. Bind memory
reads, products, calls and lanes before comparing them.

- Comparisons establish both branches. After `let x = y + k`, `x` is
  `y + k`. A bound by `min(y, z)` bounds by both operands.
- `a + b` is at least `a` where `b` is not below zero, so `v[a..a + b]`
  does not end before it begins, and has `b` elements. In general it is at
  least `a` and the lowest `b`.
- With `a` and `b` not below zero, `a / b`, `a % b`, `a >> n`, `a & b` and `a - b` are
  at most `a`. `a % b` is less than `b`, and `a & b` at most `b`. `max(a, b)` is at most
  what both are. Where `a` is below 2ⁿ, `(a * b) >> n` is at most `b`, and less where `b` is
  at least 1.
- Inside `for k in 0..n / 64`, `k * 64 + 64 <= n` holds. This works with
  `(n - 1) / 64` and other constant block sizes. The [loop bound](#operators-and-loops)
  is a separate check.
- `let s = v[0..n]` gives `length(s) <= n`. A slice retains a length
  bound for a constant start or two offsets from one name, as in
  `v[n - 8..n]`.
- `wrap` and `sat` establish no facts. Assignment forgets a name's
  facts. A loop forgets facts about everything it assigns. A `for`
  counter stays within its original bounds inside the loop only.

Bind references, fixed-length views and views containing views only as
parameters or inferred `let` bindings. A function’s buffers must not
escape through a return, a store or another argument to the same call.
Views cannot occur in state, inputs, constants, cells or foreign calls.

`if let b = &brick[i]` and `match &key[k].at` bind a held struct in place
inside an array or behind a reference. The reference expires on any
possible write to the enclosing enum or optional type, even at another
index. This includes passing writable storage containing that type.
A call cannot take both that storage and the reference. An assignment
through the reference must keep it valid until the store.

## Form

`puckc format` is idempotent. Preserve open blocks, member grouping,
single blank lines and four-space-indented documentation. Use two spaces
per level and 120 columns except for indivisible literals and line
comments. Break outer constructs first. Format `if` arms alike.

## Documentation

Use `///` on modules, exports, interface functions and the members of an
exported struct, enum or state. Elsewhere it is a remark, which `--fix` mends.
Backtick names must resolve locally, in an import or in the language.
Use backticks for names containing underscores. Capitals are exempt.

After a function, `begin` or `tick` put its `every`, then its `example`, if present.
Each runs alone. Write one condition, assignment, void call, `let` or `for`
per line. Continue inside brackets or before `and` or `or`.
On failure, `else { return }` fails the example and
`else { return x == 0 }` tests the condition instead.
In both, `let own = stack(State)` makes a state of this module as a world begins it:
its defaults, seeded streams, and what `begin` does with every input at rest.
`let keys = stack(Keys.State)` does the same for an owner. Then
`tick(own = &own, keys = &keys, pad = Pads.Stick(dir = (1, 0), buttons = 0))` runs this
module’s own tick once. An input that is left out is at rest; an owner that the tick
reads must be given. A `begin` that reads an owner waits for `begin(own = &own, keys = &keys)`,
and a remark (`X005`) says where it did not run. An example that calls `begin` runs it only there.
Other modules’ ticks need a world.
Calls may reach concrete modules in the same sources, excluding
host, foreign code, cells, interface bindings and optional CPU instructions.

`every` accepts numbers, vectors, booleans, enums, structs, optional
values of these types and views of numbers. For a single number it tries the
[edges](../bootstrap/Compiler/Products/Trials.cs) first, exhausting ranges
of up to 400 values. Sampling uses 400 repeatable cases.

`check` runs both. `build`, `compose` and `link` check without running.
`serve` and live `run` try affected cases after publication.
Errors confined to documentation, examples or properties leave products
and build keys unchanged and allow live updates.

## Diagnostics

A diagnostic states the problem in its first line and shows the source line. A `note` gives the
reason or a fact behind it, and `help` says what to do.

Each edit says how far it can be trusted. `--fix` applies only a `fix`, which keeps the meaning of
the program. A `suggestion` is probably what was meant, and the author decides. A `placeholder`
only makes the program check, for example by writing 0, and appears only with `--json`, which prints
one object per diagnostic. With both flags each line describes a diagnostic that remains in the
edited file. Errors of the composer keep the codes of its formats.

One mistake is told once, where it is. What rests on it is told after
it is mended, so an empty list is the only proof that nothing else is
wrong. `also` lists the other places of the same missing name. An
`info` does not fail the check.
