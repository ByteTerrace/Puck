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

`shown(pos - eye)` subtracts matching `fixed64` scalars or vectors before
conversion. Compare occupant IDs with `shown_before` and `shown_now` to
avoid interpolating across slot reuse. An enum or optional value and its
payload come from one tick (latest by default). Payloads bound by `match`
or `if let` follow the same conversions.

## 2. Migration

`check` accepts a draft. Compose into the previous output directory to
check `old` against the previous plan and layout. Rename a state field
with `level: fixed64 = 0 from height` or drop it with `retired total`.
A field that was renamed retires its earlier names too.
See [key reuse](layout.md#5-field-identity-and-lineage).

Keep `migrate` until every save that matters has crossed the layout change.
Without it, older saves can silently take [derived values](layout.md#7-zeroing-and-what-migrations-derive).
Changing units alone leaves the layout unchanged. See [when migration runs](plan.md#6-migration-programs).

Write `migrate` beside `state`. Here a tank that counted whole litres
counts millilitres from now on.

```puck
state {
  millilitres: u64 = 0
  retired litres
}
migrate { millilitres = u64(old.litres) * 1000 }
```

Read previous state through `old`, using old variant names. Supply missing
values and override derived ones in order. Unassigned state fields keep
derived values or defaults, even on early return. Assign each state field
without arrays at most once. Write array elements in place.

## 3. Ports

All inputs bound to `seat pad` agree on one record type. Use a state
struct without arrays and with all zeros at rest, or an array of optional
records for several players. See [device mappings](input.md#7-device-events).

`export drive = pad` publishes a seat. Another world binds
`port link from Pilot.drive` like a seat. Samples take the latest
completed export, at least one tick late. See [port state and runtime limits](input.md#5-ports).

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
  and vector lanes. Without context, integers default to `i32`.
  Decimals and vectors require a type, but shader code takes a decimal
  as `float32`.
- Evaluate bare integer expressions before checking that the result
  fits the type. Width-dependent `~`, `wrap` and `sat` require a typed
  operand, as in `wrap(5u8 - 6)`.
- In a [fixed-point formula](arithmetic.md#fixed-formulas), a decimal
  beside an integer defaults to `fixed64`. In a product expected to give
  `fixed64`, a literal or integer paired with `unit64` takes `fixed64`.
- An integer converts implicitly to a fixed-point destination if its
  inferred range fits. Conversion to `float32` and conversions in shaders
  require explicit syntax. An integer quotient also requires explicit
  conversion. In a fixed-point or floating-point context, bare integer
  division must have no remainder. `8 / 2` gives 4. Use `7.0 / 2` for 3.5.
- A `const` without a type stands for its expression in parentheses. The
  place of use supplies the type, and nothing is rounded at the name: one
  `const wide = 12` sizes `[Cell; wide]`, ends `0..wide` and scales a
  `fixed64`. Its value is a bare number or `true` or `false`, built from
  literals, `bits(T)`, other such constants, `+ - * / % << >> & | ^`,
  `min`, `max`, `abs` and `clamp`.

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

- Reads carry the declared range. Prove writes, arguments and returns fit
  after [rounding](arithmetic.md#1-notation) or handle [failure](#failure).
- Read-only views accept narrower element ranges. Writable views and
  references require identical ranges. Atomics, `load` and `store` use
  unrestricted words. Raw and foreign code must preserve declared ranges.
- Prove fixed-point `sqrt` inputs nonnegative, divisors nonzero, shifts
  valid and [integer results](arithmetic.md#3-integers) in range.
  `wrap` covers its expression, `sat` one operation. At the signed minimum
  `sat(-x)` and `sat(abs(x))` give the maximum, `wrap` the minimum.
  Only `unit64` allows wrapping fixed-point sums and differences.

#### What is always proved

Every compiler proves at least what follows, so a range can be worked out by hand.
It is a lowest and a highest number, and may leave out zero.

| Code | Its range |
|---|---|
| number | itself |
| name | that of the value it was last given, or its declared one |
| state field, member, element, result of a call | the declared one, else the type's; a result bounded by a parameter ends where what the call gives for it does |
| `a + b`, `a - b`, `a * b`, `a << n`, `a >> n`, `a / b` | from the least to the greatest of what the four pairs of ends give |
| `a / b`, with zero left out between `b`'s ends | for integers no farther from zero than `a`, and from zero where neither is negative; for fixed-point numbers the type's |
| `a % b` | on `a`'s side of zero, no farther than `a` and nearer than `b`'s farther end |
| `a & b` | from zero to the highest end of the side that is never negative, the lower one of two |
| `a \| b`, `a ^ b`, neither negative | from zero to the least 2ⁿ − 1 that is no less than either |
| `min`, `max`, `clamp(x, a, b)` | end by end for two or more, `clamp` as `min(max(x, a), b)` |
| `abs(a)` | how far `a` may lie from zero |
| `if c then a else b` | from the lower lowest to the higher highest end, each read where `c` says so |
| conversion, `floor`, `round`, `raw` | what the two ends become |
| `wrap`, `sat` | as without it where that fits, else the type's, or the ends held at the type's |
| `x * x` | also never below zero, for a name `x`, or in a fixed-point formula for any `x` of names, numbers, `+ - *`, `abs`, `min`, `max` and `clamp` |
| `a + (b - a) * t`, fixed-point, with `a` a name and `t` in `0..=1` | from the lower lowest to the higher highest end of `a` and `b` |

Anything else has its type's range. A fixed-point formula is exact until a name takes it,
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
  start on, unless it only counts there. Where two ways meet, what both know remains.
- A whole or fixed-point name only counts in a loop if each assignment to it in the body
  has the form `n = n + e`, `n = e + n` or `n = n - e`, `e` does not name `n`, and nothing
  else there can change it. A call that is given `&state` can change every state field. Where a loop
  has at most N turns and a turn adds at most `s`, `n` lies within `(N - 1) * s` of its start at
  the top of the body, and within `N * s` after the loop and in the condition of a `while`.
  Loops in loops multiply. If a turn of a `for` adds at most 1 to a whole number, `n` keeps its
  distance to the counter too: from `n = 0`, `to[n]` is proved where `to[i]` is, until `n`
  changes, and `to[0..n]` after the loop.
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

A fixed-point formula in which a name occurs more than once is also bounded as a polynomial,
and every compiler keeps to this rule. So `t * t * (3 - t * 2)` and `a * (1 - t) + b * t` stay in
`0..=1` for names in `0..=1`, where the rules above give a wider range.

- Sums, differences, negations, products and division by a constant expand. Any other part,
  such as `abs`, `min`, `max`, `clamp`, `if`, a call, a conversion or a quotient by something
  that varies, counts as one name with its own range. Written again without an `if` or a call
  in it, such a part is the same name.
- Reads of one place in memory are one name until something may have written there, as in
  `own.t * (1 - own.t)`. A vector is one name.
- The range runs from the least to the greatest Bernstein coefficient over the names’ ranges,
  and is never wider than what the rules above give.
- The degree is at most 15 in each name. Each name’s degree plus one, multiplied together, is
  at most 1,024, so ten names fit. A formula past either limit keeps the range from the rules
  above, with its parts still bounded this way.

A `let` rounds, and its name is a new one, tied to nothing. With `a`, `b` and `t` in `0..=1`,
the first result is proved to lie in `0..=1`. The second is refused, for `s` and `t` could
both be 1:

```puck
fn mix(a: fixed64 in 0..=1, b: fixed64 in 0..=1, t: fixed64 in 0..=1) -> fixed64 in 0..=1 {
  return a * (1 - t) + b * t
}
fn loose(a: fixed64 in 0..=1, b: fixed64 in 0..=1, t: fixed64 in 0..=1) -> fixed64 in 0..=1 {
  let s = 1 - t
  return a * s + b * t  // R015
}
```

Where nothing proves a range, write [`clamp(...)`](#built-ins). A limit that a compiler
proves idle costs nothing. Our own standard library passes with the rules above the
polynomial alone.

### Bindings and calls

Module declarations are visible throughout their module. Names are distinct.
A function cannot read state fields or inputs by name and may reuse their names locally.
Ticks, migrations and passes reserve them.

- `let` binds once. `var` allows reassignment. Supply a type or initial value.
  Every path must assign before reading. `let (s, c) = pair` evaluates once
  and binds lanes or members in order. Use `_` to skip one.
  Discard an unwanted result with `let _ = f()`.
- `x += e` assigns `x + (e)`. `-=`, `*=` and `/=` work alike. Each is a
  statement and gives no value. The place is evaluated once, then its old
  value is read, then `e`.
- Name struct members and call arguments in declaration order. `positional fn`
  and variadic foreign functions take unnamed arguments. Built-ins are
  positional except `swap_if`, `add_carry`, `sub_borrow`, `cpuid` and SHA steps.
  A type argument always comes first and takes no name.
- Functions use `return`. A call may end a statement block. Shader stages
  end with their value. Recursion is forbidden.

### Functions for several types

A `where` clause selects the group of types to check at the definition.

```puck
fn ceil_divide(a: T, b: T in 1..) -> T where T in whole {
  let q = a / b
  return if a % b > 0 then wrap(q + 1) else q
}
```

| Group | Types |
|---|---|
| `unsigned` | `u8`, `u16`, `u32`, `u64`, `u128` |
| `signed` | `i8`, `i16`, `i32`, `i64`, `i128` |
| `whole` | both groups above |
| `fraction` | `fixed64`, `unit64`, `float32` |
| `number` | `whole` and `fraction` |
| `where T in u32, u64` | the types listed |

`fraction` and `number` exclude `float32` if a `T` parameter has a declared range.
Typed arguments and the expected result select a version before the
checker tests bare numbers, as in `ceil_divide(a = 10u32, b = 4)`.
If they leave a choice, the place narrows it: shaders have no fixed-point
types, and ticks, migrations, examples and constants no `float32`.
Between `fixed64` and `unit64`, bare numbers alone take `fixed64`.
In a plain function it needs an expected type, as in
`if within(a = (1, 2), b = (4, 6), r = 5)`, and takes `fixed64` there too.
`every` runs for each type except `float32`.

- `bits(T)` gives the width as a bare integer, including in ranges.
- `unsigned(T)` and `signed(T)` keep the width. `wide(T)` doubles it.
  `unit(T)` maps both fixed-point types in `fraction` to `unit64` and
  preserves `float32`.
- Use these types like `T` for conversions and vectors, as in
  `wide(T)(a)` and `unit(T)x2`.

Only modules whose [bodies travel](plan.md#1-products-and-their-keys)
can export such functions. Callers copy the selected version, so signatures
can include types such as `u128` that cannot cross module boundaries.

### Operators and loops

Precedence from low to high is `or`, `and`, `not`, comparisons
(`== != < <= > >=`), `|`, `^`, `&`, `<< >>`, `+ -`, `* / %`, unary `- ~`.
Comparisons cannot chain. Parenthesize `and` inside `or` and mixtures of
bitwise operators with arithmetic or one another. `and`, `or` and
`if c then a else b` evaluate only the operands needed.

`for i in a..b` counts upward in the endpoints’ type unless the counter
declares one. Bare integer endpoints give `u32`, or `i32` if either is
negative. `while c bound N` tests before each iteration. Only node code
permits `while c unbounded`.

`bound N` sets the iteration limit (at most 2³² − 1). A counted loop may
omit it for a proved maximum of 2²⁰ iterations, or 2³² − 1 when ending at
`length(view)`. Exceeding the limit faults before a counted loop starts or
when a `while` would continue. An explicit exit like `bound 64 else { return none }`
handles that case. Its `break` or `continue` targets the enclosing loop.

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
and returns a `u32`. Declare each as a state field or struct member without a
default. Streams cannot occur in collections, pass by value or be shown.

Shader functions work lane by lane. `sqrt` gives zero below zero.
`fract`, `smoothstep(from, to, x)`, `pow(x, y)` for nonnegative `x`, `exp`,
`shade_sin`, `shade_cos` and `shade_angle` use device rounding. Angles are
in turns. Saturating `floor` and `round` yield `i32` or `u32`.

A floating-point overload follows its fixed-point function immediately
with the same function and parameter names. Replace fixed-point types
with `float32`. Shaders use this overload. Ticks, examples and constants
use the original. Inside functions, arguments decide first, then the
expected result.

## 5. Node and stub code

A `ptr` expression requires a `raw module`, even for implicit conversions
from references or `Host`. This includes address arithmetic, memory access
by address, `address`, `cell`, `claim`, `foreign` and `platform` implementations.

For every node using an entry, its `takes` list must name all other raw
modules, including indirect imports and platform implementations.
Worlds admit none.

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

State arrays `[T; N]` can nest and hold structs. Arrays and structs
containing them stay in place.

- Use member defaults, otherwise zero. Ranges excluding zero need a
  valid default. Constructors may omit defaulted members. State may
  omit an initializer if every member has a default. Stack storage
  requires zero-compatible types.
- For elements without arrays, a table initializer in a state field
  or member supplies all N elements in order unless every member
  has a default. See [enum defaults](#10-exports-enums-and-flag-sets).
- Assignment copies like-typed arrays, fixed-length views and structs
  containing arrays, even through references. Embedded views and streams
  prevent copying. Equality also excludes floating-point numbers, vectors,
  addresses and padding gaps.

A parameter `w: &World` refers directly to a struct. A tick may pass a
state struct by reference only if it contains an array or lies in one
(`&cars[i]`). Otherwise pass it by value.
References in raw modules require node effect.

Across module boundaries use `&Seat` for an exported struct and `ptr`
for a private one, including the module’s own `&State`.
See [owner calls](#8-worlds) and [lifetimes](#proofs-and-lifetimes).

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
`Exit(n)` returns `none` for an unknown number. Store the integer in
structs filled by the OS or a driver.

A flag set (`set Use: u32 { read = 1 write = 2 }`) admits every underlying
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

`stack([T; N])` gives a zeroed writable buffer up to 1 MiB. Use state
element types in simulation. `stack(Cursor)` gives a struct in place. Pass it on as `&cursor`.
Raw `claim([T], p, n)` and its writable form check the byte count.
The caller guarantees address, alignment, contents and lifetime.
`address(v)` recovers the address. On integer views `load` and `store`
access unaligned little-endian bytes at the start as integers, integer
vectors, enums or flag sets.

### Failure

Prove each access or end the binding or assignment with `else`. The first
failed access, `claim` or range check, or a call returning `none`,
skips the assignment and enters the block. Leave by `return`, `break` or `continue`. Successful checks hold for
later statements. Only fallible expressions allow `else`. Call statements, returns, conditions and operands behind
`and`, `or` or `then` require proof.

Before `else`, evaluate scalar integer sums, differences and products
[exactly](arithmetic.md#3-integers). In `gold = gold + found - spent else { return }`,
only the final result must fit the operands’ type. In `half * (a + b)`
with `half: fixed64`, the integer sum must fit `fixed64`.
Failure takes the `else` branch. Vector lanes still require proof.

- A function returning `T?` gives a value or `none`. T may be a scalar,
  vector, view, enum or struct without arrays. Another function returning
  an optional value may return the call directly.
- State, structs, arrays, parameters and variables can hold optional
  values of [enum payload types](#10-exports-enums-and-flag-sets).
  The default is `none`. Assign a value or `none` and test with `== none`.
- `if let x = v[i]` binds only on success and permits an `else` block.
  Stored optional values and calls returning them work likewise.
  In a binding, assignment or return, `find(k = a) else find(k = b) else 0`
  tries each alternative only if the preceding one gave no value.

### Proofs and lifetimes

Beyond [inferred ranges](#what-is-always-proved), the checker tracks
`a + k <= b` between integer names, including lengths of named views.
Value-preserving conversions retain the name. Bind products, calls and
lanes before comparing them.

- Comparisons constrain both branches. `let x = y + k` establishes
  equality. An upper bound of `min(y, z)` implies both bounds.
- `a + b` is at least `a` plus the lower limit of `b`. For nonnegative
  `b`, the slice `v[a..a + b]` has length `b`.
- For nonnegative `a` and `b`, `a / b`, `a % b`, `a >> n`, `a & b` and
  `a - b` are at most `a`. Also `a % b < b` and `(a & b) <= b`.
  `max(a, b)` keeps any common upper bound. If `a` is below 2ⁿ,
  `(a * b) >> n` is at most `b`, strictly less for positive `b`.
- Inside `for k in 0..n / 64`, `k * 64 + 64 <= n` holds. This works
  with `(n - 1) / 64` and other constant block sizes. The
  [iteration limit](#operators-and-loops) is separate.
- `let s = v[0..n]` gives `length(s) <= n`. A slice retains a length
  bound for a constant start or two offsets from one name (`v[n - 8..n]`).
- `wrap` and `sat` establish no relations. A `for` counter retains its
  original bounds only inside the loop.

Bind references, fixed-length views and views containing views only as
parameters or inferred `let` bindings. A function’s buffers must not
escape through a return, a store or another argument to the same call.
Views cannot occur in state, inputs, constants, cells or foreign calls.

`if let b = &brick[i]` and `match &key[k].at` bind a struct payload in place
inside an array or behind a reference. The reference expires on any
possible write to the enclosing enum or optional value, even at another
index. This includes passing writable storage containing that type.
A call cannot take both that storage and the reference. An assignment
through the reference must keep it valid until the store.

## Form

`puckc format` is idempotent. Preserve open blocks, member grouping,
single blank lines and four-space-indented documentation. Use two spaces
per level and 120 columns except for indivisible literals and line
comments. Break outer constructs first. Format `if` branches alike.

## Documentation

Use [`///`](words.md#comments) on modules, exports, interface functions
and exported types’ members, variants and state fields. Backtick names
must resolve locally, in an import or in the language. Use backticks for
names containing underscores. Capitals are exempt.

After a function, `begin` or `tick`, put `every` before `example`. Each runs
alone. Write one condition, assignment, void call, `let` or `for` per line.
Continue inside brackets or before `and` or `or`. On failure, `else { return }`
fails the example and `else { return x == 0 }` tests that condition instead.

In either block, [`stack(State)` and `stack(Keys.State)`](author.md#give-the-ferry-a-key)
start local and owner state with defaults and seeded streams. Initialization
runs `begin` with inputs at rest unless it reads an owner or the example
calls it explicitly. Call only this module’s `begin` and `tick`, passing
`own` first and every owner input read. Omitted seat inputs are at rest.
Number inputs read by these calls need defaults. Calls may reach concrete
modules in the same sources. They exclude host, foreign code, cells,
interface bindings and optional CPU instructions.

`every` accepts numbers, vectors, booleans, enums, structs, optional
values of these types and views of numbers. For a single number it tries
[edges](../bootstrap/Compiler/Products/Trials.cs) first, exhausting ranges
up to 400 values. Sampling uses 400 repeatable cases.

`check` runs both. `build`, `compose` and `link` check without running.
`serve` and `run` try affected cases after publication. With `--ticks`,
`run` tries them at the end and exits with 1 if one fails.
Errors confined to documentation, examples or properties leave products
and build keys unchanged and allow live updates.

## Diagnostics

`puckc check --fix` applies only [edits marked `fix`](words.md#messages).
`--json` writes one object per diagnostic. With both flags, each line
describes a remaining diagnostic in the edited file. The composer keeps
format error codes.

`also` groups uses of a missing name. Further errors can surface after
a correction because the checker suppresses dependent diagnostics.
