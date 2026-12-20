# Language reference

For a complete world see [Move a ferry](author.md). For numeric results see
[arithmetic](arithmetic.md). [PIR §4](pir.md#4-effects-and-the-verifier) defines
the effects inferred from each block and its calls.

## 1. Source and drawing

Names are case-sensitive ASCII letters, digits and underscores, starting with a
letter or underscore. Built-ins need no import. Whitespace separates tokens.
A line break before `(` or `[` starts a new value. `//` ends at the newline.
Hex integers start with `0x`.

Source and text are UTF-8. Write direction marks only by escape. In `let s = "鯉"`, `s` is a view `[u8]` of three bytes.
Only a raw module asking for `ptr` gets an address with a zero after the bytes. Write bytes as `[2, 0, 97]`.
On one line use `\n`, `\r`, `\t`, `\0`, `\"`, `\\` or a Unicode scalar in hex, `\u{1F41F}`.
End a line with `"""` to take the following lines literally, joined by LF. The closing `"""` begins a line after
zero or more spaces. Omit that many leading spaces from each line. Empty lines may stand bare.

In `tick`, state, inputs and constants are in scope. Writes to state are
immediately visible and persist. In a pass, only snapshots are visible.
Each `pass paint: graphics(screen)` draws over the previous pass in declaration
order. Only the first can specify `clear`. See [frame §3](frame.md#3-what-a-shader-reads)
for geometry, bindings and storage.

- A vertex takes `i: vertex_index` and optionally `n: instance_index`.
  Return clip coordinates or a tuple such as `(position, ink: float32x3, cell: u32)`.
  The fragment takes additional outputs in identical order with matching names
  and types. Floats interpolate under perspective. Integers come from the first vertex.
  Return `color0` or use `discard` in the fragment block to leave the pixel unchanged.
  Stage blocks expose `screen_size` as a `float32x2` in pixels.
- Passes with `depth` share a fresh depth buffer per frame. Larger `z / w` is
  nearer (0 far, 1 near). A fragment returning `(color0, position)` can move
  depth behind the triangle only. Without depth the pass draws unconditionally.
  `blend = over` takes premultiplied colour, `blend = add` adds. Blended passes
  with depth test without writing depth. Draw opaque first, then far to near.
- `shown(field)` accepts members and proved indices. Fixed lanes become
  `float32`, booleans stay boolean, and integers and the numbers of sets through
  32 bits become `i32` or `u32` by signedness. An enum stays an enum, and has the
  name of the last tick: none lies between two. Ask it as a tick does, by
  `shown(door) == .open` or `match shown(key[n].at) { shelf { } body(b) { } deck(d) { } }`.
  What an arm takes out is read there and as `shown` gives it, `g.to` of a struct
  as well. Of a `T?`, `if let b = shown(brick[n]) { }` does the same, and
  `shown(glow) else 0.0` gives a number. For distant coordinates
  `shown(pos - eye)` subtracts matching `fixed64` scalars or vectors before
  float conversion. For reused slots compare `shown_before` and `shown_now`
  on the occupant id and skip interpolation if it changed.

## 2. Migration

`check` accepts a draft without typing `old` against a predecessor.
For composition keep the previous plan and layout in the same output directory.
Use [lineage](layout.md#5-field-identity-and-lineage) for renames and removals
(`level: fixed64 = 0 from height`, `retired total`). For incompatible edits,
put a `migrate` block in the module for that transition. Remove it on the next edit:
once its work is done, `F004` says so, and the module is built and runs without it.

Read previous state through `old`. Assign each field without arrays once. What a
`return` leaves unassigned keeps its derived value, or its default where none is derived.
Write array elements in place. Stores override [derived values](layout.md#7-zeroing-and-what-migrations-derive)
in order. Unmatched parts start at their defaults. Where an enum becomes another
type, match on the old names. Review generated conversions before accepting them.

## 3. Ports

`seat pad` is a place for a player. It gives what the input takes that it is bound
to, and all inputs of one seat take the same: `input helm: Pads.Stick`, or any other
struct that state can hold, without arrays and all zeros at rest. `[Pads.Stick?; 4]`
has places for several, of which `pads[i]` is `none` while nobody sits there. What a
player held when they leave is the module's to say, by `if let` and `else`.
A node plays a world where its devices fill each seat's record, as
[std's Stick](../src/std/pads.puck). A recording plays with any.
A world can publish a seat with `export drive = pad`. Another declares
`port link from Pilot.drive` and binds it like a seat.
A sample uses the newest completed export, at least one tick late.
See [port state](input.md#5-ports) for the runtime restriction.

## 4. Values and control

### Types and literals

Use `bool`, signed or unsigned integers of 8, 16, 32, 64 or 128 bits,
`fixed32`, `fixed64`, `unit64`, structs, enums and sets. Float code also has
`float32`. Append `x2`, `x3` or `x4` for vectors. Parentheses group expressions
and form vectors. Brackets form arrays, including `[x]` for one element.

`unit_vector(v)` maps a `fixed64` or `unit64` vector to its
[`unit64` direction](arithmetic.md#vectors) of the same width.

A number takes its type from what it meets where it stands: the other operand, the
declared type of the name, field or constant it goes to, the parameter or the result.
That goes through `+ - *`, `min`, `max`, `clamp`, the arms of an `if` and the lanes
of a vector, and no further than the expression. When a product must give `fixed64`,
a literal paired with `unit64` takes `fixed64`. It must where it goes to one or stands
beside one, as `0.5 * u` does in `q > 0.5 * u` with a `fixed64` q. A whole number that meets nothing is
`i32`. A decimal or a vector that meets nothing is refused (`T039`): write its type
behind one number, `0.1fixed64 + 0.2 == 0.3`, and that settles the others it meets.
Any number may have one, by the type's whole name, `5u8`. It does not round, as
`fixed64(0.1)` does.

### Ranges

Write `speed: fixed64x3 in -300..=300` to bound each lane. A whole or fixed number can have constant ends on a field,
member, parameter, result, `let`, `var` or array element. In types, loops and slices, `a..b` stops before `b` and `a..=b` includes it.
Omitted ends use the lane limit, as in `hz: u32 in 1..`.

Each read carries its declared bounds. Prove writes, arguments and returns
after [rounding](arithmetic.md#1-notation) or handle failure with §11's `else`.
An empty range is invalid. Read-only views accept tighter element bounds.
A whole number as a result may be bounded by a parameter of its type, as in
`fn floor_modulo(a: T, b: T in 1..) -> T in 0..b`, and a `u64` also by a view's length.
For `u64 in 0..length(items)?`, a present result indexes the caller's view.
Writable views and references require identical bounds. Atomics, `load` and
`store` use unrestricted words. Raw and foreign code must maintain bounds.

Bind a memory read to narrow it further. Prove nonnegative inputs to fixed `sqrt`, nonzero divisors,
valid shift counts and in-range integer results. `wrap` covers the expression
inside it. `sat` covers one integer operation. `sat(-x)` and `sat(abs(x))`
give the signed maximum at the minimum, and `wrap` the minimum itself. Only `unit64` also accepts wrapping
fixed sums and differences.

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
| `min`, `max`, `clamp(x, a, b)` | end by end, `clamp` as `min(max(x, a), b)` |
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
- A condition holds in its branch, in the body of its `while`, and after an `if`
  whose other way leaves. In `for i in a..b`, `i` lies from the lowest end of `a` to
  below the highest of `b`.
- Assigning a name ends what was known of it. So does a loop that assigns it, from its
  start on. Where two ways meet, what both know remains.
- Where no number is left, no run comes, and all is proved.

A compiler may prove more. It then accepts more or makes faster code, and never refuses
what a weaker one accepts: a refusal says that something is not proved, or follows from the
rules above, and never from what else a compiler found. What one has accepted
every later one accepts; `front/accepted` keeps [a record](accepted.txt). For `t` in `0..=1` the curve
`t * t * t * (t * (t * 6 - 15) + 10)` stays there too, but these rules give `-5..=10`.
Its author writes [`clamp(...)`](#built-ins). A limit that a compiler proves idle costs nothing.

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

`for i in a..b` counts upward in the endpoints' type. Bare whole endpoints
give `u32`, or `i32` if either is negative. Override with `for i: i8 in -8..8`.
`while c bound N` tests before each iteration. A counted loop also needs
`bound N` unless its length is proved small or it ends at `length(view)`. A bound is a maximum of
2³² − 1 iterations. Excess work faults before a counted loop starts or
when a while would continue. A bound can instead have an exit,
`bound 64 else { return none }`. Its `break` or `continue` targets the
enclosing loop. Only node code permits `while c unbounded`.

### Built-ins

Type names convert values. [Arithmetic](arithmetic.md) defines conversions,
`raw`, `from_raw`, `unit_raw`, roots, rounding, bit operations and wide products.
Spell the wide operations `mul_wide`, `add_carry` and `sub_borrow`. The last
two take `a`, `b` and a boolean `carry` or `borrow`. They return `sum` and
`carry` or `difference` and `borrow`.

`clamp(x)` takes its bounds from the receiving name, field, array element,
argument or result. It means `clamp(x, low, high)` with that range's inclusive
lane endpoints. A whole-number type supplies its own limits when there is
no narrower range. For example, `i32(clamp(x))` keeps a wider integer within
the limits of `i32` before converting it. Without bounds, give all three
arguments (`R018`). A result ending at a parameter or view length needs
proof that the range is nonempty before clamping to that end.

```puck
fn fade(t: fixed64 in 0..=1) -> fixed64 in 0..=1 {
  return clamp(t * t * t * (t * (t * 6 - 15) + 10))
}
```

A constant can call a function, also one of another module that is not raw.
Elsewhere a simulation call that is given only constants is worked out too when
the module compiles, if it takes fewer than 65,536 steps.
Evaluation allows no floats and at most 4,194,304 steps. Use an array
comprehension for a computed table as in [Angles](../src/std/angles.puck).
Constants and table elements can also be vectors or structs, as in
`const zones: [Zone; 2] = [Zone(at = (0, 4)), Zone(at = (9, 4))]`.

- **Streams:** Give each generator its own field, as in `state { sea: stream wave: u32 = 0 }`.
  In `tick { wave = next(sea) }`, each evaluated call advances the field once and returns a `u32` (arithmetic §4).
  A stream can be nested in a struct but never in a collection. It has no authored default, cannot be copied
  as a value or shown in a pass, and survives edits by the usual key and lineage rules (layout §5).

Shader functions operate lane by lane on floats. `sqrt` gives zero below zero.
`fract`, `smoothstep(from, to, x)`, `pow(x, y)` for nonnegative `x`, `exp`,
`shade_sin`, `shade_cos` and `shade_angle` use device rounding. Angles are in turns.
Saturating `floor` and `round` yield `i32` or `u32`. A fixed function can have a
second body immediately following it with the same name and parameter names,
substituting floats for fixed types. Shader calls and calls with float arguments
select this form, and ticks, examples and constants the fixed one. In a function the
arguments that tell the two apart say it, or else what the call goes to. Shader helpers inline across modules.

## 5. Node and stub code

Only a `raw module` may use a `ptr` expression, even to pass it on. This includes implicit conversions
from a reference or `Host`, address arithmetic, loads, stores and atomics on addresses, `address`, `cell`,
`claim`, `foreign` and implementing a `platform` interface. Elsewhere use views (§11). A view may still
be sliced, indexed, loaded from and, when writable, stored to.

The entry module names every other raw module the program or node takes, including indirect imports and
platform implementations. For example, `raw module Launcher takes Files, Window` admits Launcher itself,
Files and Window. The same list serves every node with that entry. Without `takes` it admits no others.
Only the entry's list counts. A world admits none, even if a module writes its own list.

- `ptr` is an address: `load(u32, p + 4)`, `store(u32, p, x)`, `null`, `u64(p)` and `ptr(n)` for a `u64`. `stack(64)` is a zeroed buffer of the
  function's own, at most 1 MiB per buffer. On x86-64 the entire frame including saved registers, return address and outgoing slots
  must fit a signed 32-bit byte count (`R008`). `cell context` gives the stub 64 bytes (`abi.md` §7) at `address(context)`.

### Memory and processors

- `exchange(u64, p, x)`, wrapping `add(u32, p, x)` and
  `swap_if(u64, at = p, expected = e, value = x)` return the old word.
  The conditional write requires equality. For alignment and ordering see
  [PIR §3.4](pir.md#34-words-that-threads-share).
- `u32x4` loads and stores transfer 16 bytes, low lane first, at any address.
  Operators and `bswap` run by lane. Tuples can rearrange lanes.
- CPU `u64x4` permits loads, stores, addition, XOR, AND, OR, constant shifts,
  lane permutations, scalar broadcast, integer conversions, `clamp` and multiplication with both inputs
  proved below 2³² per lane. Calls passing or returning it must inline.
- In node code `cpuid(leaf = ..., subleaf = ...)` yields EAX, EBX, ECX, EDX.
  Check OSXSAVE before `xcr0()`. Guard `sha256_rnds2`, `sha256_msg1`
  and `sha256_msg2` with a feature check ([PIR §3.6](pir.md)).
  Compare the reserved `host_interface_hash` table with the first 32 bytes
  at `host: Host` before calling [HostTable entries](abi.md) by name.
  `const one: [u8; 32] = layout(Pads.Stick)` is the name that a plan has for a
  seat of that record.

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

`[T; N]` in state holds N numbers, vectors, booleans, enums, sets, structs
or nested arrays. Arrays and structs containing them stay in place.
Initialize elements from member defaults, otherwise zero. Omit the initializer
or use `= 0` for zeros. A range excluding zero needs a valid default.
An array whose elements hold no array can begin as a table is written, as in
`body: [Body; 8] = [Body(at = (4, 0)), Body(at = (9, 0))]`. Write every element
unless all members have defaults.
Struct construction may omit defaulted members. State can omit a default
when all members have one. Zeroed stack storage requires zero-compatible types.

Like-typed arrays, fixed-length views and structs containing arrays support
whole assignment, including through references. Exclude embedded views and
streams from such copies. Equality also excludes floats, vectors, addresses
and padding gaps. Otherwise pass a view (§11). `fish[..]` reads unless a
writable view is requested. `&fish[..]` requests writing explicitly.

- **References:** a parameter `w: &World` names a struct in memory; `&State` is this module's own state. `w.count` reads
  that memory each time, and `w.count = 1` writes it. `&desk.seats[i]` passes one on. See §11 for local bindings. Callers of
  an export pass its reference as `&Seat` when the struct is exported (§10) and as a `ptr` when it is not, as `&State` never is. A
  reference or the `Host` passes where a `ptr` is needed.
- In a tick pass a struct by reference when it lies in an array or contains one.
  For example, `step(car = &cars[i])` lets `fn step(car: &Car)` change that element.
  Other state structs pass by value. References in raw modules require node effect.
- `Seat(p)` is the struct at the address `p`, to read, assign or refer to with `&`. Its members may then be `ptr`s too.
- `address(w.name)` is where a member lies, and `size(Seat)` the bytes of a type or of a place, by `layout.md` §2.

## 7. Nodes

See [the scheduler](../src/node/scheduler.puck) for declarations.

A `node` is composed to a node plan (`plan.md` §2), which the stub maps and runs. `os` is `windows` or `linux`. `entry` is the
instance whose module exports `run(host: Host, arena: ptr, boot: ptr) -> u32` (`abi.md` §1); the second parameter may be `&State`. Other instances follow as
in a world, without inputs, ticks or passes. `worlds` is the most worlds it runs, and where the entry's state has an array
`worlds`, its length. `retiring` is the most plans it retires at once. The budget is the node's pools, which it reserves
whole at startup. Include code, gpu, scratch, staging and worlds.

## 8. Worlds

Worlds and nodes share a namespace. A world declares a rate dividing 50,400,
seats, instances and a [budget](budget.md). Bind each input by name.
Name repeated instances separately, as in `left: Lift(lever = pad)`.
Rename with `from` to preserve state. Removing an instance drops its state.

In [world order](plan.md#4-one-tick-in-order), run all new instances’
`begin` blocks, then all `tick` blocks. Both have the same scope.
Resuming, renaming or editing an existing instance never reruns `begin`.

An [owner input](author.md#give-the-ferry-a-key) such as `input keys: Keys`
binds an earlier instance and imports its module. Only the owner writes its
state. `export state` permits direct reads. Passes see only local state.

- An owner call supplies the first `&State` argument implicitly, runs
  immediately and cannot return a view. Functions can take an instance
  as a parameter.
- In the owner's own tick pass `own = &state` explicitly. Fields are
  written before and reread after the call. So it stands by itself: as a
  statement, as what an `if` asks, or as all that a `let` or an assignment
  takes. What was proved of the fields ends there, for its `else` too.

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

`enum At { shelf deck hand }` is a type of up to 256 names, and nothing else is a
value of it. Write a name with a dot before it wherever the type is known, as in
`at = .shelf` and `if key.at == .shelf`, and `At.shelf` elsewhere. Equality and
inequality are defined. Ordering is absent.

A name may hold a value: `enum At { shelf deck(u8 in 0..4) go(Go) }`, a number, vector,
bool, enum or a struct of them without arrays. Two values belong in a struct. Write
`at = .deck(3)`. `==` compares the name and what it holds together. What a name holds is
taken out in its arm, as a copy (§11 for the place itself): `match at { shelf { } deck(d) { n = u32(d) } go { } }`.
A pass asks it by `match shown(at)` (§1).

Where something outside gives the numbers, an enum has them, over a signed or
unsigned integer of 8 through 64 bits: `enum Exit: u32 { good = 0 refused = 1 }`.
Only these convert. `u32(exit)` gives the number, and `Exit(n)` an `Exit?`, for an
unnamed number is none. A struct that the OS or a driver fills holds the number.

A `match` has an arm for every name, in which the names stand bare, and no `else`.
Arms may share names in a list. To ask for one name write `if key.at == .shelf`.

An enum in state says what it begins as, also as the member of a struct in an array:
`at: At = .shelf`, and `row: [At; 4] = .shelf` for each element, as `rows: [[At; 4]; 2] = .shelf`. Names may be added
and put in another order. `slot from deck` renames, and `shelf from hand, deck` says
what names that are gone become ([layout §7](layout.md#7-zeroing-and-what-migrations-derive)).
What they held goes along. `shelf from deck()` says that it goes: the name, and not what
it held. These brackets stay with the name for good. A name that held nothing and now
does says what that begins as, `shelf(u8 in 0..6 = 5)`.

`set Use: u32 { read = 1 write = 2 }` has bits for names, supports `| & ^ ~` within
the same type and converts both ways, with any number. `retired old = 4` keeps the
number of a name that went.

## 11. Views

### Access

`[T]` reads elements. `&[T]` also writes and passes as either kind,
spelled `v` or `&v`. Read-only access extends to nested views.
`[T; N]` and `&[T; N]` as parameters require exactly N elements,
proved or checked. A known length can pass to an unsized view.
`length(v)` gives the count as `u64`. `size(v)` gives bytes, at most 2³² − 1.

Slice tables and arrays with `v[..]`, `v[a..b]`, `v[a..=b]` or `v[a..]`.
Write zero explicitly for a prefix. Indices and ends are nonnegative integers
up to 64 bits. `&v[i]` refers to a struct element. Overlapping views observe
writes in statement order.

`stack([T; N])` gives zeroed writable storage, up to 1 MiB per buffer.
Use state element types in simulation. `stack(Cursor)` gives a struct reference.
Raw `claim([T], p, n)` and its writable form check the byte count.
The caller guarantees the address, alignment, contents and lifetime.
`address(v)` recovers the address. On integer views `load` and `store`
access little-endian bytes at the start, unaligned, as integers, integer
vectors, enums or sets.

### Failure

- Prove each access or end its binding or assignment with `else`.
  The first failed access, `claim` or optional call enters that block,
  which must leave by `return`, `break` or `continue`. Success establishes
  the checks for subsequent statements. Call statements, returns,
  conditions and operands behind `and`, `or` or `then` require proof.
- **`T?`** is the result of a function that may have no answer, by `return none`, over a scalar, vector, view, enum or struct without an array; `return x` gives `x`.
  Handle absence in a `let`, `var` or assignment with `else`, or return the
  call directly from another function with an optional result.
  In a binding, assignment or return, `find(k = a) else find(k = b) else 0`
  tries each alternative only if the previous one gave no value.
- A `T?` is also kept, in state, a struct, an array, a parameter or a `var`, over
  what a name of an enum may hold (§10): `brick: [Brick?; 6]`. It begins as `none`
  where no default stands. `brick[i] = none` and `brick[i] = Brick(...)` assign it.
  Read it as an optional result: `if let b = brick[i] { ... }`, or with `else`.
  `brick[i] == none` and `at == .shelf` ask it whole. `T??` is refused.
- `if let x = v[i] { total = wrap(total + x) }` binds `x` only in the
  success block. An optional call works the same way. Add an `else` block
  for a missing value.

### Proofs and lifetimes

In addition to [ranges](#ranges), the checker tracks `a + k <= b` between
names of whole numbers, including lengths of named views. Bind memory reads
and conversions before comparing them.

- Comparisons establish both branches. `let x = y + k` gives only
  `x <= y + k`. A bound by `min(y, z)` bounds by both operands.
- With `a` and `b` not below zero, `a / b`, `a % b`, `a >> n`, `a & b` and `a - b` are
  at most `a`. `a % b` is less than `b`, and `a & b` at most `b`. `max(a, b)` is at most
  what both are.
- `a - b` of an unsigned type needs no more proof where `b <= a` is known.
- `for k in 0..n / 64` gives `k * 64 + 64 <= n`, so that `v[k * 64..k * 64 + 64]`
  needs no question where `n` is `length(v)`. The same holds for `(n - 1) / 64` and
  for other constants.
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

`if let b = &brick[i] { b.hits = 1 }` and `match &key[k].at { go(g) { g.far = 2 } ... }`
name a struct that a `T?` or a name of an enum holds, where it stands. Other values
are taken out as copies. Such a name ends at whatever may write an enum of that
type, whichever index it has: an assignment, or a call that is given a writable
place with one in it. Using it later is `E014`, and so is a call that is given both.
So is an assignment through it whose value ends it.
It lies in an array or behind a reference, since a tick keeps other fields as values.
See [ABI §1](abi.md) for exports.

## Form

`puckc format` is idempotent. Preserve open blocks, member grouping and single
blank lines. Use two spaces per level and 120 columns except for indivisible
literals and line comments. Break outer constructs first. Keep all arms of an
`if` consistent. Preserve four-space-indented documentation verbatim.

## Documentation

Use `///` on modules, exports, interface functions and exported members.
Backtick names must resolve locally, in an import or in the language.
Use backticks for names containing underscores. Capitals are exempt.

After a function put its `every`, if any, then its `example`. Each runs
alone. Write one statement per line, continuing inside brackets or before
`and` or `or`. A statement is a condition that must hold, an assignment, a
call without a result or a `let`. On a missing value, `else { return }` fails
the example and `else { return x == 0 }` tests the condition instead.
Calls can reach concrete modules in the same sources. They cannot reach a
host, foreign code, cells, interface bindings or optional CPU instructions.

Pair a property with a case that distinguishes answers it allows. For
example, swapping sine and cosine preserves the sum of their squares.

```puck
fn most(a: u32, b: u32) -> u32 { return max(a, b) }
every(a: u32, b: u32) {
  let m = most(a = a, b = b)
  m >= a and m >= b
  m == a or m == b
}
example { every(a = 4, b = 4) }
```

Inputs can be numbers, vectors, bools, enums, structs, optional values
of these types and views of numbers. Restrict inputs with a range.
The compiler tries 400 repeatable cases and first tests the
[edges](../bootstrap/Compiler/Products/Trials.cs) of a single number.
It exhausts single ranges of up to 400 values. A passing sample is no proof.

`check` runs the examples and properties. `serve` and live `run` try affected
ones after publishing. Errors confined to documentation, examples and
properties leave products and build keys unchanged and do not prevent
a live update. `build`, `compose` and `link` check these without running them.

## Diagnostics

`puckc check --json` gives locations, problems and edits.
`--fix` applies only edits known to preserve meaning, such as naming positional
arguments in declaration order. Proposals marked `standIn` stay in the report.
These include guessed names, changes of type or bounds, invented values,
deletions and choices about overflow or rounding.

For an unproved range, `R015` shows the proved and promised endpoints in
lane units. Choose `clamp(...)` to keep the nearest endpoint or put an
`else` that leaves on the binding or assignment to handle failure.
`--fix` makes neither choice.

With `--fix --json` each line describes a remaining diagnostic in the edited
file. Composer errors retain their format codes.
