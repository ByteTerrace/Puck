# The language: one page

The examples give the grammar. See `../design/choice.md` decision 20 for semantics, `layout.md` §5 for field identity
and `arithmetic.md` for numbers.

Whitespace is flexible. Names are distinct and case sensitive (ASCII letters, digits and underscore, no leading digit). Built-ins need no imports.

Source and text are UTF-8. Write direction marks only by escape. In `let s = "鯉"`, `s` is a view `[u8]` of three bytes.
Only a raw module asking for `ptr` gets an address with a zero after the bytes. Write bytes as `[2, 0, 97]`.
On one line use `\n`, `\r`, `\t`, `\0`, `\"`, `\\` or a Unicode scalar in hex, `\u{1F41F}`.
End a line with `"""` to take the following lines literally, joined by LF. The closing `"""` begins a line after
zero or more spaces. Omit that many leading spaces from each line. Empty lines may stand bare.

### 1 · Local lift

```puck
module Lift
input lever: Stick
state {
  height: fixed64 = 0
  offset: fixed64 = 0.1
}
const stride: fixed64 = 0.01
tick {
  height = clamp(height + lever.y * stride, -1, 1)
}
pass paint: graphics(screen, clear = (0, 0, 0, 1)) {
  vertex(i: vertex_index) -> position {
    (corner(i) + (shown(offset), shown(height)), 0, 1)
  }
  fragment -> color0 { (0, 1, 1, 1) }
  draw 3
}

world Hall {
  rate 60
  seat pad: Stick
  Lift(lever = pad)
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

The block sets the effect. In a tick, read state, input and constants by name. Assign only state. Assignments take effect immediately. An unassigned field keeps its value. A function gets a value and gives a value back, and the tick assigns it: `eye = Springs.follow2(s = eye, ...)`. What is small comes back so; what is large, as a lift with its calls and doors, is changed where it stands: `Lifts.step(car = &car[0])` (§6). Stick components like `lever.x` and `lever.y` are normalized to −1 through 1. Use parentheses, unary minus, multiplication before addition and subtraction, and `clamp(value, low, high)`.

Write whole or decimal numbers without suffixes. Context supplies the type. Where nothing around it does, a whole number is an `i32` and a decimal a `fixed64`; in a pass, in a function that only passes call and in one that takes or gives `float32` and no fixed number, a decimal is a `float32`. Simulation uses saturating fixed point in metres, wide `fixed64` (Q48.16) or narrow `fixed32` (Q16.16). Round to nearest, ties to even. Use `fixed64(value)` before arithmetic on a narrow field and `fixed32(value)` to saturate back. A new field starts at its declared default. Fields containing arrays may omit their zero default (§6). Changing a constant leaves live state alone.

Only the pass uses floats. There `shown` gives a state field or a part of one as the frame has it: a fixed number as a `float32` in screen units (one per metre), between the last two ticks. A stage calls the functions of its module, and those of an imported one, where all that they use is `bool`, `i32`, `u32` or `float32` and they read no memory: their code goes into the shader. Give a pair in horizontal, vertical order and an RGBA tuple. The vertex result joins a pair with depth and w. For indices 0 to 2, `corner` supplies a triangle's three offsets. The fragment result colours it. Use the screen and draw settings shown. `draw 3, instances = 8` draws eight, and a vertex that takes `n: instance_index` knows which it is.

A vertex may give more than its place: `vertex(i: vertex_index) -> (position, ink: float32x3, cell: u32)` returns a tuple of that many values, and `fragment(ink: float32x3, cell: u32) -> color0` takes the same names and types in the same order. A `float32` or a vector of them reaches a fragment as a mixture of its triangle's three, true under perspective; an `i32` or a `u32` is that of the triangle's first vertex. `discard` in a fragment's own block leaves it without a colour, and what was there stays; the rest of the block is skipped.

`screen_size` in a stage's own block is how many pixels wide and high the picture is, a `float32x2`.

A module may have several passes. They draw in their order, each over what is there: `pass school: graphics(screen)`. Only its first may have a `clear`.

`pass hull: graphics(screen, depth)` is drawn only where nothing nearer is, and then is the nearest there itself. All passes with `depth` share one, which is empty when a
frame begins. Near is what the vertex gives: of `(x, y, z, w)` the greater `z / w`, from 0, endlessly far, to 1. For an eye that looks along −z, `(x * k, -y * k, near, -z)` has that:
the screen's y goes down, and `near` is the least distance seen, so that far places keep as many bits as near ones. A pass without `depth` is drawn over all, whatever is nearer.

A pixel may lie elsewhere than its triangle: `fragment(way: float32x3) -> (color0, position)` gives beside the colour a place as the vertex gives one, by the same function. So a ball
can be drawn on two triangles and hide and be hidden as a ball. The triangle has to stand before the thing: a pixel is held at or behind it, and the card then need not ask
for pixels whose triangle is hidden already. The way that a pixel looks is what the vertex hands it: the place of the corner, seen from the eye.

`blend = over` lays a colour over what is there: the fragment gives it already times its alpha, so `(colour * a, a)`. `blend = add` adds it. With `depth` such a pass is hidden by what is
nearer and hides nothing itself, so it comes after the passes that do, and among its own the farther first.

### 2 · Narrowing and renaming

Change the offset declaration and insert the migration between the tick and pass. Assign each field without arrays once from the previous layout. §6 covers arrays.

```puck
offset: fixed32 = 0.1
migrate {
  height = old.height
  offset = fixed32(old.offset)
}
```

Use the same output directory for both versions. `check` accepts a draft with no old layout and leaves the types of
`old` reads open. Building it requires the previous plan and layout (`F004` if missing).
At the next edit remove that migration. Names carry identity. To rename height, write `level: fixed64 = 0 from height` and use level for its state references. Keep that lineage on later edits.

### 3 · Remote lift

Replace the local world with these two. Each declares ticks per second and CPU and GPU limits. Export the seat directly. Bind the input to a typed port sampling the newest completed export, at least one tick late.

```puck
world Pilot {
  rate 60
  seat pad: Stick
  export drive: Stick = pad
  budget { cpu 64 KiB, gpu 1 MiB }
}
world Hall {
  rate 60
  port link: Stick from Pilot.drive
  Lift(lever = link)
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

## Beyond the page

What the slice's `fixed64x2` state and the stub need, in the same style: one way to write each thing, and context gives the
type. The page above stays the whole of what a world's author meets first.

### 4 · Values and control

```puck
module Meter
input lever: Stick
struct Reach { low: fixed64 high: fixed64 }
state {
  pos: fixed64x2 = (0, 0)
  count: u32 = 0
  retired total
}
const limits: [fixed64; 3] = [0.25, 0.5, 1]  // a table: read by index
fn within(x: fixed64, reach: Reach) -> fixed64 {
  if x < reach.low { return reach.low }
  return min(x, reach.high)
}
tick {
  var best = limits[0]
  for i in 0..3 {
    if limits[i] < abs(pos.x) { continue }
    best = limits[i]
    break
  }
  pos = pos + lever.dir * 0.01
  pos.y = within(x = pos.y, reach = Reach(low = -best, high = best))
  count = wrap(count + 1)
}
```

**Ranges.** Write `speed: fixed64x3 in -300..=300` to bound each lane. A whole or fixed number can have constant ends on a field,
member, parameter, result, `let`, `var` or array element. In types, loops and slices, `a..b` stops before `b` and `a..=b` includes it.

```puck
module Ranges
fn slot_of(n: u32) -> u32 in 0..8 { return n % 8 }

fn fill(cells: &[u8 in 0..20; 8], last: u32 in 0..8) {
  for i in 0..=last { cells[i] = u8(i) }
}
example {
  let cells = stack([u8 in 0..20; 8])
  let leader = slot_of(n = 15)
  fill(cells = cells, last = leader)
  cells[leader] == 7
  length(cells[0..=leader]) == 8
}
```

A read gives the ordinary number with the promised bounds. The compiler proves each write, including arguments and returns, after rounding. Empty ranges are errors.
For fixed numbers and vectors, `a + (b - a) * t` stays between `a` and `b` when `t` lies in `0..=1`.
When a value might fall outside, write `clamp(value, low, high)` or give the assignment an `else` that leaves (§11).
The fix keeps a whole index inside its range, as in `turn = min(turn + 1, 3)`. For a fixed range missing only its upper end it suggests `..=`.
A result can end at a parameter: `fn held(items: [Item], by: u32) -> u64 in 0..length(items)?`. The function proves it once at each `return`, and whoever calls it knows it of the view that they gave,
so `items[at]` needs no `else` after `let at = held(items = items, by = me) else { ... }`. The result is a `u64`, and so is a parameter that is an end itself, as in `u64 in 0..=n`.
A read-only view can take elements with a tighter range. Writable views and references require the same bounds.
Use unrestricted words for atomics, `load` and `store`. Raw addresses, `claim` and foreign code must uphold the promises they make.

- **Types:** `bool`, `i8`…`i128`, `u8`…`u128` (each twice the one before), `fixed64`, `fixed32`, `unit64`, a `struct`, an `enum` (§10), and in a pass `float32`. A name says
  what a value is, then its bits, then its lanes: `fixed64x2`, `i32x4` and `float32x3` are vectors, of 2 to 4. A number nothing else types is `i32` when whole, else `fixed64` (`float32` in a pass).
  In either order a bare decimal takes the other number’s lane type (`fixed64`, `fixed32`, `unit64` or `float32`, refused beside whole numbers), except that a `unit64` factor takes a `fixed64` partner when the product is required to be `fixed64`.
  Bare whole numbers follow the same rule and also take whole types. With no type given, a decimal or a vector anywhere among bare operands gives them the fractional default.
- **Values:** `let` keeps its value, `var` changes. Each needs a type or a first value, and is read only where every path gave
  it one. A struct's value names its members, in the order it declares them. Names are distinct, inside a module too, and a
  module's own stand throughout it, whatever their order. A function may reuse state field names for parameters and locals
  because it cannot see those fields by name. A tick, migration or pass still reserves them.
- `let (s, c) = Angles.sincos(turns = angle)` evaluates once. Give one name per vector lane or struct member in order.
  Use `_` to skip any of them and `var` for mutable names.
- **Operators,** loosest first: `or`, `and`, `not`; `== != < <= > >=`, which do not chain; `|`, `^`, `&`, `<< >>`, `+ -`, `* / %`;
  unary `-` and `~`. Parentheses are asked for where an `and` stands in an `or`, and where `| ^ & << >>` meet arithmetic or each other:
  `(a + b) & c`. They group, and make vectors, `(x, y)`. An array is `[1, 2, 3]` or `[x]` for one element. Where a value may also stand,
  the semicolon distinguishes an array type `[T; n]`. The first argument of `claim` names a view type `[T]` or `&[T]`.
  `if c then a else b` is a value. `and` and `or` run their right side only when it matters.
- **Functions:** `clamp min max abs round floor`, and a type's name converts: `fixed64(n)`, `fixed32(x)`, which saturates, `u8(n)`. `fn` sees its parameters
  only and ends in `return`; its blocks hold statements, and the last may be a call. A pass's blocks end in their value. No recursion.
- **Calls** name every argument, in the order the function declares them: `Bytes.copy(to = p, from = q, count = 8)`. A function whose
  arguments need no telling apart is declared `positional fn`, and then takes no names; a variadic foreign one is always so. What the language
  has itself goes by place, but for `swap_if`, `add_carry`, `sub_borrow`, `cpuid` and the SHA-256 steps. A type stands first and has no name.
- **Loops** stop: `for i in a..b` counts up to but not including `b`, and `while c bound N` asks `c` before each round. `bound N` says that there are
  never more than `N` rounds; a `for` whose length is not known to be small states it too. One that comes to its bound with more to do does not go on
  as if it were done: the program ends there by a fault that names the loop, as in `Http.parse loop 1`. A `for` asks before its first round, and not
  at all where its length is proved. Where data from outside may be longer, an `else` says what happens then, and leaves by `return`, `break` or
  `continue`, which are those of the code around the loop: `for i in 0..n bound 64 else { return none } { ... }`. A loop that runs as long as the program, or
  waits for another thread, is `while c unbounded`; that is node code, which no tick, shader or example has. `i` has its ends' type; two bare whole
  numbers make it `u32`, or `i32` when either is negative: `for i in -8..8`. `for i: i8 in -8..8` names another.
- **Whole numbers are proved.** `+ - *` must fit their type, a divisor must not be zero, a shift must be below the width, an index
  inside its table. Ranges come from declarations, loops, comparisons, `clamp`, `min`, `max`, `&` and `%`. Where a range is not enough, `wrap(a + b)` keeps the
  low bits (of everything inside it) and `sat(a + b)` saturates the one operation. For the least signed integer, `sat(-x)` and `sat(abs(x))`
  both give the greatest, lane by lane. Both forms require a whole-number result, except that `wrap` also takes `unit64`.
  Fixed arithmetic already saturates. Neither form applies to a float result.
- **What a shader computes.** Over a `float32` or a vector of them, lane by lane: `sqrt(x)` (0 below 0), `fract(x)`, `smoothstep(from, to, x)`, `pow(x, y)`
  of an `x` not below 0, and `exp(x)`. `sat(floor(x))` and `sat(round(x))` give the whole number, an `i32` or a `u32`, and the last one that there is
  for a float past it. `shade_sin(turns)`, `shade_cos(turns)` and `shade_angle(v)`, in turns, are what a library's float forms stand on. Each device rounds
  these its own way, so a function that uses one is a shader's: shaders call it, and such functions, and nothing else does (`E003`).
- **One name, two bodies.** A function over fixed numbers may be followed by its float form: the same name and the same names of arguments, with `float32`
  where the first has fixed numbers. A call in a shader gets the float form, as does any with a float among its arguments, and in a function over floats any without a fixed number. Only shaders call one, so it takes and gives
  vectors across modules.
- **Whole products, and longer numbers.** `mul_wide(a, b)` is all of a product: a `u128` of two `u64`, an `i128` of two `i64`.
  `add_carry(a =, b =, carry =)` adds two `u64` and a `bool` and gives a struct, `sum` and `carry`; `sub_borrow(a =, b =, borrow =)` gives
  `difference` and `borrow`. Nothing is lost, so nothing is proved. `u64(p >> 64)` and `wrap(u64(p))` are a `u128`'s two words, and
  cost nothing to take.
- **A product without carries.** `clmul(a, b)` takes two `u64` and returns a `u128`. Each argument gives a bare integer literal
  the type `u64`. For every set bit in `b`, the result includes `a` shifted left by that bit's index, combined by `^`. `clmul(x, 0xFFFFFFFFFFFFFFFF)`
  has at each bit whether the ones of `x` up to there are odd: what lies between two quotes, sixty-four characters at a time. It is the product of checksums and of hashes
  over fields of two.
- **A checksum.** `crc32(h, x)` is CRC-32C's state, a `u32`, after the eight bytes of a `u64`; a checksum begins with `0xFFFFFFFF` and ends with `~h`. It is linear, so words that
  differ alike give states that differ alike, whatever the words: multiply what it gives before it serves a table.
- **Directions and turns.** `unit64` has 62 fractional bits and holds −2 up to, but excluding, 2. Write `turns: unit64 = 0.25` for a quarter turn.
  Arithmetic saturates. Use `wrap(turns + step)` to cross the endpoints without changing phase. A direction times a `fixed64` length gives
  `fixed64` in either order. Convert a length with `unit64(clamp(x, -2, 1.99998))` or prove the range; a whole number has to be proved from -2 to 1. `fixed64(u)` rounds once.
  `unit64x2`, `unit64x3` and `unit64x4` work lane by lane. In a pass `shown` presents these values as floats.
  Let an angle run on with `wrap(turns + step)`: the picture follows it over the end. Cut it to 0 to 1 only for a text, since a picture goes back through all that the cut takes off.
- `raw(x)` gives a `fixed64` in `i64` units of 1/65536. `from_raw(n)` reverses it, saturating `i64` minimum to the least fixed value.
  For `unit64` the scale is 2^62 and `unit_raw(n)` is the exact inverse.
- At `|x| ≥ 11,863,283.203033447265625`, `fixed64` holds `x * x` at its maximum, while `Vectors.within` compares and `Vectors.distance` takes the root using full-width squares.
- **Rates.** For `fall: Rates.Rate` in state, `fall = Rates.step(rate = fall, per_second = speed, hz = 60)` gives steps `fall.step` that
  add up to exactly `speed` in 60 ticks from zero; `step2`, `step3` and `turn` do so in the plane, in space and in turns.
  Give the same positive tick count each time (zero acts as one). Start again from zeros when resetting the quantity or changing the time base.
- `sqrt(x)` takes `fixed64`, `fixed32`, `unit64` or `float32` lane by lane. Prove every fixed lane nonnegative, for example with `sqrt(max(x, 0))`. The endpoints follow through the root, so `1 / sqrt(max(x, 1))` needs no further guard.
- `isqrt(n)` gives the floor square root of a `u64` as a `u64`.
- **A word's bits.** On `u32` and `u64`: `rotl(x, n)` and `rotr(x, n)` move `x`'s bits `n` places up or down, those that leave one end
  entering at the other; `n` has `x`'s type and counts modulo the width, so nothing is proved. `popcount(x)` is how many bits are one;
  `lzcnt(x)` and `tzcnt(x)` are the zeros above the highest one and below the lowest, the width when `x` is 0. `bswap(x)`, on `u16` too, has
  the bytes in the other order: `bswap(load(u32, p))` reads a big-endian word and `store(u32, p, bswap(x))` writes one.
- A comment runs from `//` to the end of the line. A `(` or `[` on a new line begins a new value.
- **A constant may be worked out:** `const half_slope: unit64 = turns_of(slope = 0.5)` calls a function of its own module, which the compiler runs. So a table holds what a formula says, and the
  formula stands beside it: `const sine: [unit64; 12] = [for k in 0..12 { sine_term(k = k) }]` ([Angles](../src/std/angles.puck)). Such a function uses no floats, no other module and at most 4,194,304 steps.
- **A table holds structs and vectors too:** `const zones: [Zone; 2] = [Zone(at = (0, 4), name = Name.hall), Zone(at = (9, 4), name = Name.stairs)]`, read by `zones[i].at` or whole by `zones[i]`.
  Where a struct says what its members begin as, an element names only the others. A single constant may be a struct as well.
- A field removed from state leaves its name behind: `retired total`. A struct's members take `from` and `retired` too, since state
  holds them. State holds no pools or handles yet.
- **Streams:** Give each generator its own field, as in `state { sea: stream wave: u32 = 0 }`.
  In `tick { wave = next(sea) }`, each evaluated call advances the field once and returns a `u32` (arithmetic §4).
  A stream can be nested in a struct but never in a collection. It has no authored default, cannot be copied
  as a value or shown in a pass, and survives edits by the usual key and lineage rules (layout §5).

No type is wider than 128 bits. A longer number is words in memory, and each word's sum hands the next its carry:

```puck
raw module Long
export fn add(a: ptr, b: ptr, to: ptr) -> bool {
  var carry = false
  for i in 0..4 {
    let word = add_carry(a = load(u64, a + i * 8), b = load(u64, b + i * 8), carry = carry)
    store(u64, to + i * 8, word.sum)
    carry = word.carry
  }
  return carry
}
export fn subtract(a: ptr, b: ptr, to: ptr) -> bool {
  let w0 = sub_borrow(a = load(u64, a), b = load(u64, b), borrow = false)
  let w1 = sub_borrow(a = load(u64, a + 8), b = load(u64, b + 8), borrow = w0.borrow)
  let w2 = sub_borrow(a = load(u64, a + 16), b = load(u64, b + 16), borrow = w1.borrow)
  let w3 = sub_borrow(a = load(u64, a + 24), b = load(u64, b + 24), borrow = w2.borrow)
  store(u64, to, w0.difference)
  store(u64, to + 8, w1.difference)
  store(u64, to + 16, w2.difference)
  store(u64, to + 24, w3.difference)
  return w3.borrow
}
export fn scale(a: ptr, by: u64, to: ptr) -> u64 {
  var high: u64 = 0
  for i in 0..4 {
    let part = mul_wide(load(u64, a + i * 8), by) + u128(high)
    store(u64, to + i * 8, wrap(u64(part)))
    high = u64(part >> 64)
  }
  return high
}
```

Written one after another, as in `subtract`, the steps become one `sub` and then `sbb` after `sbb`: what stands between them
may be loads, stores and `mul_wide`. They are functions and not operators because each gives two things, and a struct names
both where `+` has room for one. The carry is a `bool`, so only a carry can be passed as one. Both are Rust's `carrying_add`
and `borrowing_sub` (its `bigint_helper_methods`) under names that say what comes out. `scale` needs no carry: the largest
product of two words has room for one word more, which the range proof knows.

### 5 · The node and the stub

Only a `raw module` may use a `ptr` expression, even to pass it on. This includes implicit conversions
from a reference or `Host`, address arithmetic, loads, stores and atomics on addresses, `address`, `cell`,
`claim`, `foreign` and implementing a `platform` interface. Elsewhere use views (§11). A view may still
be sliced, indexed, loaded from and, when writable, stored to.

The entry module names every other raw module the program or node takes, including indirect imports and
platform implementations. For example, `raw module Launcher takes Files, Window` admits Launcher itself,
Files and Window. The same list serves every node with that entry. Without `takes` it admits no others.
Only the entry's list counts. A world admits none, even if a module writes its own list.

The checker follows calls across modules and refuses a tick or shader that reaches raw memory, the host or the OS (`front/effects`).

```puck
raw module Hello takes Words
import Words
cell context
foreign win64 "kernel32.dll" {
  fn GetStdHandle(which: u32) -> ptr
  fn WriteFile(file: ptr, bytes: ptr, count: u32, written: ptr, overlapped: ptr) -> i32
}
foreign win64 {
  fn window(handle: ptr, message: u32, w: u64, l: i64) -> i64 {
    store(u32, address(context), message)
    return 0
  }
  fn callback(value: u32) -> u32
}
entry(start: ptr) -> u32 {
  let written = stack(8)
  let out = GetStdHandle(which = Words.output())
  if WriteFile(file = out, bytes = "hello, puck", count = u32(length("hello, puck")), written = written, overlapped = null) == 0 { return 1 }
  return load(u32, written) & 1
}

raw module Words
export fn output() -> u32 { return 4294967285 }
fn line(host: Host) { host.log(text = "ready", length = length("ready")) }
```

- `ptr` is an address: `load(u32, p + 4)`, `store(u32, p, x)`, `null`, `u64(p)` and `ptr(n)` for a `u64`. `stack(64)` is a zeroed buffer of the
  function's own, at most 1 MiB per buffer. On x86-64 the entire frame including saved registers, return address and outgoing slots
  must fit a signed 32-bit byte count (`R008`). `cell context` gives the stub 64 bytes (`abi.md` §7) at `address(context)`.
- **Words that threads share:** `exchange(u64, p, x)` writes `x`, `add(u32, p, x)` adds it with wrapping, and
  `swap_if(u64, at = p, expected = e, value = x)` writes it only over `e`. Each reads and writes a `u32` or `u64` at a multiple of its size as one step, gives the word that was
  there, and is seen by every thread in one order, which no `load` or `store` around it crosses. Plain loads stay in order, and so
  do plain stores: write a block, then `store` the word that says it is ready, and whoever `load`s that word sees the block. Only a
  `load` may be seen before an earlier `store`; where that matters, make the store an `exchange` (`pir.md` §3.4).
- **Four words at once:** `load(u32x4, p)` and `store(u32x4, p, v)` read and write 16 bytes, lowest lane first, at any address.
  The operators and `bswap` work by lane, and `(a.y, a.z, a.w, b.x)` puts lanes together. `sha256_rnds2(hgdc =, feba =, words =)`,
  `sha256_msg1(words =, next =)` and `sha256_msg2(words =, last =)` are the processor's SHA-256 steps (`pir.md` §3.6). Not every processor has them: ask
  `cpuid(leaf =, subleaf =)`, which gives `(eax, ebx, ecx, edx)`, or the host's `cpu()`, and keep a portable path beside them. A tick runs
  none of these, so its answer never rests on the processor.
- **Four `u64` at once:** a `u64x4` in processor code is one register, and has what one or two instructions do to it: `load` and `store`,
  `+` (in `wrap` where it may pass), `^`, `&`, `<<` and `>>` by one constant, `*` where both sides are proved below 2^32 in every lane, its own lanes
  in another order, and a number beside it in every lane. Anything else is refused, and the fix writes the lanes (`T034`). A function that takes or
  gives one has its body put where it is called; a call where that cannot be is refused by name (`R013`).
- In node code, `xcr0()` returns the OS-enabled processor state mask as a `u64`. Call it only after checking OSXSAVE
  (bit 27 of `cpuid(leaf = 1, subleaf = 0).z`). See `abi.md` §1 for the AVX test.
- `export fn` is what another module's `import` calls as `Words.output()`. An exported function passes numbers, vectors, bools, addresses, enums,
  structs of those without an array, and references to any struct. Types and constants are exported too (§10).
- `host: Host` is the HostTable (`abi.md` §5): its entries are called by name.
- `host_interface_hash` is a built-in constant table of type `[u8; 32]`, available to node code. The compiler supplies
  the hash of the same HostTable it uses to check calls. Compare `address(host_interface_hash)` with the first 32 bytes
  at `host` before calling any entry. The name is reserved, and indexing follows the usual table bounds.
- `foreign win64`, `foreign sysv` or `foreign c` declares foreign functions (`abi.md` §2); `c` is the platform's C convention,
  for C APIs reached through pointers, and one image calls it on either platform. With a library, an executable imports them
  (`as "symbol"` and `version "GLIBC_2.34"` may follow one); without one, the call's first argument is the function's
  address, `callback(at = p, value = 1)`, and no parameter of its own is an `at`. One with a body is entered by foreign code, and `address(window)` is what the OS is given. A last
  `...` parameter makes it variadic.
- `entry` makes the module a program: it takes the platform's start value (the PEB on Windows, the address of `argc` on Linux)
  and gives the exit code.

The stub calls a mapped export with `foreign puck`. Declare its fixed signature without a library, then pass the export
address first. `address(f)` on a local function gives its Puck address, or the inbound thunk for a `win64` or `sysv`
callback. The declaration must match the target. All arguments and results across these boundaries are scalars.
The example installs one entry into a HostTable whose header and other slots the caller has prepared (`abi.md` §5).

```puck
raw module Launch
foreign puck { fn run(host: ptr, arena: ptr, boot: ptr) -> u32 }
cell last
fn log(bytes: ptr, count: u64) {
  store(u64, address(last), count)
}
export fn launch(target: ptr, host: ptr, arena: ptr, boot: ptr) -> u32 {
  store(ptr, host + 56, address(log))
  return run(at = target, host = host, arena = arena, boot = boot)
}
```

Use `0x` for hexadecimal integers. Pointer offsets count bytes. `address` also accepts a constant table.
Extra arguments to a variadic foreign call are integers, bools or pointers. A Linux example uses a versioned import.

```puck
raw module Probe
foreign sysv "libc.so.6" {
  fn print(format: ptr, ...) -> i32 as "printf" version "GLIBC_2.2.5"
}
entry(args: ptr) -> u32 {
  let ready: ptr = "ready"
  let n = print("%s %d\n", ready, 7)
  return u32(n & 255)
}
```

### 6 · Arrays in state and references in node code

`[T; N]` holds N elements in state layout. T may be a number, vector, bool, enum, set, struct or another array.
An array, or a struct containing one, stays in place. Without a default its elements and members begin as they say, or as zeros: omit it, or write `= 0` for the zeros.
An array of what holds no array itself can begin as a table is written: `body: [Body; 8] = [Body(at = (4, 0)), Body(at = (9, 0))]`, or `[for k in 0..8 { born(k = k) }]`. Where every member says what it begins as, the elements
past the last one written begin so; else all are written.
A struct says what a member begins as where zero is wrong for it: `struct Place { at: fixed64x3 = (0, 0, 0) turn: unit64x4 = (0, 0, 0, 1) }`. Then `Place(at = p)` may leave the
other out, a state field whose members all have one needs no default, and every element of an array begins so, as does one that an edit adds. `stack` gives zeros, so it refuses such a struct.
Arrays of one type, and structs that hold some, copy by `a = b` and compare by `==` and `!=` wherever they lie, views whose types say that
length among them (§11): `plan.name = stick`, `own = data[0..32] else { return }`, `row.identity = identity`. What has a view or a stream
in it is not copied so, and what has a float, a vector, an address or a gap in it is not compared. No array is a value otherwise: none is
kept in a `let`, passed or returned.
A bounded number can begin at zero if its range includes zero. Otherwise give the field or member a default before using it in state or an array.
A reference lets `to = from` replace the whole struct, including its arrays.
Read and assign elements and members in order. Each read sees earlier writes, including through a view.

```puck
module Reef
struct Fish { pos: fixed64x2 speed: fixed64x2 }
state {
  fish: [Fish; 64]
  depth: [u8; 2560]
}

tick {
  for i in 0..64 {
    fish[i].pos = fish[i].pos + fish[i].speed
    if fish[i].pos.x > 1 { fish[i].speed.x = -fish[i].speed.x }
  }
  let cell = clamp(floor((fish[0].pos.x + 1) * 1280), 0, 2559)
  depth[cell] = sat(depth[cell] + 1)
}
```

An index must lie inside the array (§11). A load starts with the range of its type. Bind it to a local to narrow it further.
The usual arithmetic rules apply, including saturation of fixed numbers and explicit `sat` for integer overflow.
`for i in 0..length(fish)` costs the same as `0..64`. A tick passes `fish[..]` to `[Fish]` for reading or `&[Fish]` for writing.
Without a requested type it only reads. `&fish[..]` explicitly requests writing.

On edit the composer keeps unchanged arrays and extends them with their initial values, applying the usual element conversions
where possible (`layout.md` §7). Shrinking or changing an element incompatibly requires a `migrate`. It reads only
the old state. Stores override the derived bytes in order. Parts with no derived value start at their defaults.
Widening a range carries its values over. Narrowing one needs a migration such as `speed = clamp(old.speed, -200, 200)`.
For example, after reducing the school to 32 and adjusting the tick, this keeps the first half. The unchanged depth grid carries over.

```puck
migrate {
  for i in 0..32 { fish[i] = old.fish[i] }
}
```

In a shader, `shown(fish[i].pos)` selects a snapshot element with a proved index. Fixed numbers give `float32`, bools stay
bools and integers and enum numbers up to 32 bits give `i32` or `u32` by signedness, lane by lane. A fixed number lies
between the last two ticks, as far as the frame does; the others are what the last tick left. `shown_now(place)` and `shown_before(place)` give one of the two ticks itself.
A slot that the tick used again held something else before, and so does a place after a leap, so there the way between means nothing: where
`shown_before(puff[i].born) != shown_now(puff[i].born)`, draw `shown_now(puff[i].pos)`.
Each frame copies both ticks of every field that a pass shows, whole: an array of 1 MiB is 2 MiB a frame, however little of it is drawn.
A `float32` has 24 bits, so a place 1 km out is known to 0.06 mm and one 10 000 km out only to a metre. `shown(fish[i].pos - eye)` takes one `fixed64` place
from another, or a vector from its like, in whole numbers first: what is near the eye is drawn as exactly there as at the origin.
The [shoal world](../worlds/shoal/shoal.puck) draws the grid that they mark in one pass and the eight fish over it in another, an instance each.

Node code keeps its state in its own `state` block, so the composer knows its layout and migrates it as it does a
world's (`layout.md` §7). It reaches it in place, through a reference.

```puck
raw module Desk
struct Seat { name: [u8; 16] taken: u32 }
state {
  rounds: u32 = 0
  seats: [Seat; 4] = 0
}
fn take(seat: &Seat, name: ptr) {
  for i in 0..16 { seat.name[i] = load(u8, name + i) }
  seat.taken = 1
}
export fn run(host: Host, desk: &State, boot: ptr) -> u32 {
  for i in 0..4 {
    if desk.seats[i].taken == 0 {
      take(seat = &desk.seats[i], name = boot + 24)
      break
    }
  }
  desk.rounds = wrap(desk.rounds + 1)
  host.log(text = address(desk.seats[0].name), length = size(Seat))
  return Seat(boot + 24).taken
}
```

- **References:** a parameter `w: &World` names a struct in memory; `&State` is this module's own state. `w.count` reads
  that memory each time, and `w.count = 1` writes it. `&desk.seats[i]` passes one on. Only a parameter holds a reference. Callers of
  an export pass its reference as `&Seat` when the struct is exported (§10) and as a `ptr` when it is not, as `&State` never is. A
  reference or the `Host` passes where a `ptr` is needed.
- **In a tick** `&car[c]` passes a struct that lies in an array or has an array in it, and `fn step(car: &Car)` reads and changes it there. A state field that is a struct without
  an array has no such place: it goes by value. In a raw module a reference is node code, since other threads may write what it reads.
- `Seat(p)` is the struct at the address `p`, to read, assign or refer to with `&`. Its members may then be `ptr`s too.
- `address(w.name)` is where a member lies, and `size(Seat)` the bytes of a type or of a place, by `layout.md` §2.

### 7 · Nodes

```puck
module Idle
export fn run(host: Host, arena: ptr, boot: ptr) -> u32 { return 0 }

node Windows {
  os windows
  rate 60
  worlds 4
  retiring 2
  entry Idle()
  budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }
}
```

A `node` is composed to a node plan (`plan.md` §2), which the stub maps and runs. `os` is `windows` or `linux`. `entry` is the
instance whose module exports `run(host: Host, arena: ptr, boot: ptr) -> u32` (`abi.md` §1); the second parameter may be `&State`. Other instances follow as
in a world, without inputs, ticks or passes. `worlds` is the most worlds it runs, and where the entry's state has an array
`worlds`, its length. `retiring` is the most plans it retires at once. The budget is the node's pools, which it reserves
whole at start (`budget.md` §5): these five, and any others it names. Nodes and worlds share one set of names.

### 8 · Worlds

Worlds have no bare addresses.

Two instances of a module have their own names, `left: Lift(lever = pad)`, and a renamed one keeps its state by
`Elevator(lever = pad) from Lift`. A budget may also state `tick 20 us @ deck`, `frame 1 ms @ deck` and `bake 0` (`budget.md` §1).

### 9 · Interfaces

An interface is a set of functions declared on its own; modules implement it, and an importer binds to the interface,
so one importer's image works with every implementation (`plan.md` §1). The services of an OS are a `platform`
interface, implemented once per platform by its os module.

```puck
interface Os platform {
  fn vulkan(host: Host) -> ptr
  fn open(host: Host, own: &[u8; 4096], title: [u8]) -> u64?
  fn scale(x: u64) -> u64 pure
  cost { picoseconds 65536, stack 256 KiB }
}

raw module Linux implements Os
foreign sysv {
  fn create(instance: ptr, info: ptr, alloc: ptr, out: ptr) -> i32
}
export fn vulkan(host: Host) -> ptr { return host.sym(library = "libvulkan.so.1", symbol = "vkGetInstanceProcAddr") }
export fn open(host: Host, own: &[u8; 4096], title: [u8]) -> u64? { return none }
export fn scale(x: u64) -> u64 { return wrap(x * 2) }

raw module Gpu
import Os
export fn loader(host: Host) -> ptr { return Os.vulkan(host = host) }
```

- Its functions take and give what any export may (§11), but no struct or enum: neither it nor what implements it has a type or a constant
  that others see.
- Unless it says `pure`, a function is node code. A pure implementation may use scratch. Floats require a float in its signature.
- `cost` bounds every function's time (`budget.md` §2) and stack.
- An implementation exports exactly the interface's functions, in its order, with its signatures, an effect it allows and
  costs within its bounds. It binds by the declared hash and retains its own raw mark (`plan.md` §1).
- Only a program (a module with `entry`), an os module (one that implements a `platform` interface) or a module that
  imports from a library declares the fixed conventions `sysv` and `win64` or calls `host.sym`; others call C APIs
  through pointers with `foreign c` (`abi.md` §2).

### 10 · Names that modules share, and enums

```puck
module Vk
export const most: u32 = 3
export const sizes: [u16; 3] = [4, 8, 300]
export enum Result: i32 { success = 0 not_ready = 1 device_lost = -4 }
export set Access: u64 { none = 0 color_read = 0x80 color_write = 0x100 }
export struct Wait { semaphore: u64 access: Access }
export struct Submit { count: u32 waits: [Wait; most] }

raw module Queue
import Vk
enum Phase: u32 { idle = 0 busy = 1 from working retired lost = 2 from missing }
struct Frame { phase: Phase submit: Vk.Submit }
state { frame: Frame = 0 }
foreign c { fn submit(queue: ptr, work: &Vk.Submit) -> Vk.Result }

export fn wait(work: &Vk.Submit, semaphore: u64) {
  work.waits[0].semaphore = semaphore
  work.waits[0].access = Vk.Access.color_read | Vk.Access.color_write
  work.count = min(1, Vk.most)
}
export fn run(desk: &State, queue: ptr, entry: ptr) -> bool {
  wait(work = &desk.frame.submit, semaphore = 7)
  match submit(at = entry, queue = queue, work = &desk.frame.submit) {
    success { desk.frame.phase = Phase.busy }
    not_ready { return false }
    device_lost { desk.frame.phase = Phase.idle }
    else { return false }
  }
  return desk.frame.phase == Phase.busy
}
```

- **Exports.** `export` before a `const`, `struct`, `enum` or `set` lets a module that imports this one name it as `Vk.Submit`, wherever it
  would name its own: `&Vk.Submit`, `Vk.Submit(p)`, `size(Vk.Submit)`, `claim(&[Vk.Submit], p, 1)`, a member, `Vk.sizes[i]`. A constant or a table comes by value. A
  type keeps its module: two modules' `Submit` are two types, and a reference to one never passes for the other. What an export
  rests on is exported as well.
- **Enums.** `enum Phase: u32 { ... }` is a type of its own over `i8`…`i64` or `u8`…`u64`. Each name states its number, which memory and other
  modules hold. Values compare with `==` and `!=` and have no order; `u32(phase)` is the number, and `Phase(n)` the value a number is.
- **A number without a name** is a value too: memory, foreign code and `Phase(n)` can give one. It equals no name, keeps its number, and
  nothing is proved from the names, so an enum indexes a table only through a range proved of its number.
- **`match`** has one arm for every name, written bare, and several may share it. `else` is what a number without a name does; without it such a
  number does nothing. `else` never stands for a name, so a name added later is an error at each `match` until it has an arm.
- **Sets.** The names of a `set` are bits, joined by `|`, and `&`, `^` and `~` take them apart: `used & Access.color_read != Access.none`. Two sets
  never mix, and a set has no `match`.
- **In what runs,** a name is its value's identity, as a field's is (`layout.md` §5). Names may be added, and the type widened. A new name
  says `from` its old one; one that goes is `retired` with its number and earlier names. None may be used again. A name whose number changes is
  refused (`LAY08`) unless a `migrate` says what each becomes: there `match old.phase` goes by the old names. A number kept bare may become an
  enum, and back.

Exports and their qualified names are Modula-2's, and so is the unexported struct its callers hold as an address: an opaque type. That an enum holds
any number of its type is C++'s rule for a fixed underlying type and Zig's for an enum that ends in `_`; an `else` that names nothing is
Swift's `@unknown default`. Sets are Swift's option sets. Retiring a number with its name is Protocol Buffers' `reserved`. Exported
constants would serve for sets as well, and Vulkan's C header does that; but then a stage passes where an access is needed, and
synchronization takes both, as bare `u64`s, side by side.

### 11 · Views

```puck
module Fields
export struct Cursor { rest: [u8] }

// The text up to the next stop, which the cursor then passes; none without one.
export fn until(r: &Cursor, stop: u8) -> [u8]? {
  let text = r.rest
  for i in 0..length(text) bound 4294967295 {
    if text[i] == stop {
      r.rest = text[i + 1..]
      return text[0..i]
    }
  }
  return none
}
export fn sum(data: [u8], last: &[u8; 4]) -> u32 {
  let count = load(u32, data) else { return 0 }
  let line = stack(Cursor)
  line.rest = data[4..] else { return 0 }
  var total = count
  while length(line.rest) > 0 bound 4294967295 {
    let word = until(r = &line, stop = 32) else { break }
    total = wrap(total + u32(length(word)))
  }
  last[0] = u8(total & 255)
  return total
}
```

- **A view** `[T]` is an address and how many `T` lie there, and only reads them. `&[T]` writes them too, passes as a `[T]` of the same `T`, and
  passes on as `v` or `&v` (unlike `&Cursor`, which needs `&line`). What is reached through a view that only reads only reads, including views
  inside it. `[T; 4]` and `&[T; 4]` have their length in their type: one passes as `[T]` or `&[T]`, and any view proved or checked by `else` to have 4 passes as one.
- `length(v)` is its elements as a `u64` and `size(v)` its bytes, 2^32 − 1 at most: as many as a loop's `bound` may be.
- **Where they come from.** A constant table passes where `[T]` is asked for or is sliced by `table[a..b]`. An array in state or in a struct in
  memory gives `[T; N]` or, where writable (§6), `&[T; N]`. `v[..]` gives the whole view.
  `stack([T; N])` gives `&[T; N]`, zeroed each time, up to 1 MiB charged to the stack (in simulation use state element types),
  and `stack(Cursor)` a struct there, as `&Cursor`. `claim([T], p, n)` or `claim(&[T], p, n)` is the author's word that `n` `T` lie at `p`, with `n` proved or
  checked to fit in 2^32 − 1 bytes, and `address(v)` gives the address back. Nobody checks the address, so both require a raw module.
- `v[i]` is an element, read or assigned, whole or by a member, and `&v[i]` refers to one that is a struct. `v[a..b]` is the part from `a` up to but not
  including `b`, `v[a..=b]` includes `b`, and `v[a..]` the rest; a part from the start writes `0`, `v[0..b]`. Indices and ends are whole numbers of up to 64 bits (a signed one proved
  or checked `>= 0`). `load(u32, v)` and `store(u32, v, x)` read and write little-endian bytes at the start of a view of whole numbers, `[u8]` most often (one that writes, for `store`), at any address:
  a whole number or vector of them, an enum or a set, and nothing that some bytes are not, as a struct, a `bool`, a fraction, an address or a view.
- **Each access lies inside,** proved, or the `let`, `var` or assignment it stands in ends with `else { ... }`, which leaves by `return`, `break` or `continue`
  where one does not. The `else` answers for every access, `claim` and call to its left, in order, and what it checked holds for the code after the statement
  (not inside the `else`). A call statement such as `store(u32, v, x)`, a `return`, a condition, and what stands behind `and`, `or` or `then` take no `else`;
  there an access is proved.
- **`T?`** is the result of a function that may have no answer, by `return none`, over a scalar, vector, view, enum or struct without an array; `return x` gives `x`.
  Such a call stands in a `let`, `var` or assignment with `else`, in an `if let`, or in a `return` of a function that may have no answer either and passes it on. Nothing else has that type.
- **If it is there:** `if let word = until(r = &line, stop = 32) { ... } else { ... }` runs its first block with the value, and only then. Accesses ask in it as before an `else`:
  `if let x = v[i] { total = wrap(total + x) }`. `find(k = a) else find(k = b)` after a `let`, an assignment or a `return` takes the second where the first gives none, and works it out only then.
  The last may be a plain value, `find(k = a) else 0`.
- **What is proved** comes from ranges (§4) and from one kind of fact, `a + k <= b` of two `u64`s that have names, where the length of a view with a name is one
  (`var at = 0` is `i32`, so write `var at: u64 = 0`, and bind a conversion as `let n = u64(count)` before comparing). A comparison teaches both ways;
  `let x = y + k` teaches only `x <= y + k` (so `x <= length(v)` does not prove `y + k <= length(v)`), `let s = v[0..n]` teaches `length(s) <= n` (reach `s` by
  `length(s)`), and `v[a..b]` keeps a fact for its length only when `a` is a constant, or when both ends are the same name and constants: `v[n - 8..n]` has 8. A `for` teaches that its counter stays within the original bounds, and what
  is at most `min(y, z)` is at most either. Numbers and views in memory (`r.rest`) have no name; take one out by `let`. What stands in `wrap` or `sat` teaches
  nothing. An assignment forgets what was known of its name, a loop what was known of all that its body assigns, and a loop's end teaches nothing.
- **A place** is a reference, a view whose type says its length, or one whose elements hold views, `&[[u8]]`. It stands in a parameter or a `let` (inferred
  without `: ...`, as `: [u8; 4]` and `: &Cursor` are written only on parameters) and nowhere else, so it has one origin.
- **A buffer ends with its function.** No view of one, or of an array in one, is returned, stored in a place that is not the function's own, or given to a call beside such a place that could keep it.
- Overlapping views see writes in statement order.
- Views stand in no state, input, constant, cell or foreign call. An export takes them and gives one view, vector or number, optionally with `?` (`abi.md` §1).

The facts are ABCD's inequality graph (Bodík, Gupta and Sarkar, PLDI 2000), asked on demand and without a solver, so every compiler answers alike; that an access is proved or refused and never
checked in silence is Wuffs'. `let ... else` is Rust's, and `T?` Zig's. Why, and what it costs: `design/views.md`.

## Form

A source has one form, and `puckc format` writes it: two spaces for each level, lines of at most 120 characters. Only a text, a number or a
`//` comment that is longer goes over. The author decides which blocks are open, which members of a struct, an enum or the state share a
line, and where one empty line stands; the rest follows from the tokens, so a second run changes nothing.

- What is too long is broken at its outermost place. A block on one line opens before anything in it is broken, and the blocks of one `if`
  open together. An open block is never folded again, and has a statement a line.
- A call, a function's head and a struct's value stand one argument a line, with a comma after the last. A table of numbers fills its lines.
- A long condition breaks before its `and` and `or`, a sum before its operators, and a conditional value before its `else`.
- A `///` is filled to the width; an empty one parts two paragraphs, and one set in by four spaces stays as it is. At the end of an item's
  line it stays if it fits, or else goes above. A `//` stays as it is.

## Documentation

A `///` tells another module what something is. It stands on a module, on an export or a world's, on an interface's function, and on a member of
an exported type; anywhere else a `//` says it to who reads the code. `puckc reference` writes a page for each module from these.

Every name in backticks has to be there: a parameter, a member beside it, a name of this module or of one it imports, `Bytes.copy`, or a word of
the language. A word like `this_one` is a name, so it stands in backticks. CAPITALS are the system's, and free. So a renamed function is missed
where it is told of.

An `example` stands directly after its function. Each statement starts on its own line. An expression may continue
inside brackets or before `and` or `or`.

```puck
module Pairs
/// The larger of `a` and `b`.
export fn most(a: u32, b: u32) -> u32 { return if a > b then a else b }

example {
  most(a = 2, b = 7) == 7
  let same = most(a = 4, b = 4)
  same == 4
}
```

A line is a bool that has to be true, a `let`, an assignment, or a call without a result. A `let` may end in `else { return }`, and then its value has to be there, or in
`else { return x == 0 }`, which says when there is none. An example runs alone. It may call functions from concrete modules in the same sources that compute from what they are given. It reaches no
host, foreign code, cell, interface binding or instruction that not every processor has.

An `every` says what holds for every input, in the same lines. It stands directly after its function, before the example:

```puck
every(a: u32, b: u32) {
  let m = most(a = a, b = b)
  m >= a and m >= b
  m == a or m == b
}

example { every(a = 4, b = 4) }
```

`puckc` makes the inputs, the same ones each time: 400, and for a single number all its edges first. These are both ends of the type or of its range, zero, the smallest steps beside those three, one, minus one, two,
three, a half, a quarter, the names of an enum, and each number that the code has with the two beside it. A range of no more than 400 is gone through whole. So `v: fixed64x2 in -1000..=1000` says where a sentence holds. The numbers of one input often stand near each other, so that they meet. An `every` takes
numbers, vectors, bools, enums, structs and `T?` of these, and a `[T]` of numbers. So it is tried, and no proof: 400 inputs may miss a fault.

`puckc check` runs each example and tries each `every`; `puckc serve` does so after a save, once the worlds have it, for what the save changed and what reaches that.
A failure gives the smallest input found, the lets before the line, and the `every(x = 1)` to write into the example, so that this input is asked for good:
`bits.puck:92:3: error X004: not for every input: x = 1, where p is 2; to keep it, write every(x = 1) in the example after it`.

Words, examples and every `every` change no product and no build key. A world that runs takes a save in which they are wrong, and says what is wrong. `build`, `compose` and `link` refuse
one that does not check, and run none.

## Diagnostics

`path:line:column: error CODE: problem`, then the fix as edits; `puckc check --json` gives both as data. Some fixes only
make the program check: a zero for an unknown name, a statement removed, or a `wrap`, `min` or `clamp` around what is not proved, since what happens past a range is the author's to say.
Those are marked as stand-ins, and `--fix` applies the others and leaves them to the author. With `--fix --json` each output line is a remaining
diagnostic and its offsets refer to the edited file. Adding or dropping arguments, choosing a result on failure,
and reordering calls that may write or advance a stream are choices for the author.
What the composer refuses keeps its spec's code and text (`LAY08`, `BUD01`, ...), with a place and a fix.
For `LAY08` the fix proposes a complete `migrate` block. Review its conversions before applying it.
For example, `sat(round(old.pos))` rounds a fixed vector to whole numbers and saturates to the new integer width.

| Codes | About |
|---|---|
| `L001`–`L007` | unknown character, number suffix, unclosed text, bad escape, direction mark, short or tabbed margin, invalid UTF-8 |
| `S001` `S002` `S003` `S004` | a missing token; a stray one; a word of the language as a name; no item or world begins here |
| `S005` `S006` `S007` `S008` `S009` `S010` | a `while` without `bound` or `unbounded`; nesting past 200; `&&` for `and`; chained comparisons; a file past 1,048,576 characters, which is refused whole and has no fix; two operators whose order only parentheses say |
| `N001` `N002` `N003` `N004` | an unknown name, with the nearest; a name used twice, or a function named `tick` or `migrate` as those blocks are; a second tick, state or stage; an unknown module |
| `N005` `N006` `N007` `N008` | an unknown convention, stage output or input; a constant or struct defined by itself; `old` outside a migrate; a name of the wrong kind |
| `N009` `N010` `N011` `N012` `N013` | state or an input out of reach; an unknown member, name of an enum or export of a module; an assignment to what keeps its value, or through a view that only reads; a pass without a part; imports in a circle |
| `N014` `N015` | an implementation missing, adding or reordering an interface's functions; `implements` naming no interface |
| `T001` `T002` `T003` `T004` | one type where another is needed; a number outside its type; a fraction in a whole type; a vector or list of names of the wrong length |
| `T005` `T006` `T007` `T008` | `fixed32` and `fixed64` mixed; an operator on the wrong kind; values that do not compare; an address in state |
| `T009` `T010` `T011` `T012` | an input that is no device record; an empty struct or enum; a table or array used whole; a type no foreign call takes |
| `T014` `T015` `T016` | an unsupported type name such as `pool` or `array` (write `[T; N]` for arrays), a constant of the wrong kind, a table of the wrong length or missing brackets |
| `T017` `T018` `T019` `T020` | a type no export passes; the wrong number of arguments; a conversion that changes nothing; an index or a part of what has none |
| `T021` `T022` `T024` `T025` | a struct's members; a value nothing takes, or a call that gives none; an atomic on no `u32` or `u64`; an implementation's signature that differs from its interface's |
| `T026` | a reference, `&` or `size` where no struct in memory is named; a place where it could be another (§11) |
| `T027` `T028` `T029` `T030` | an enum over no whole type of 8 to 64 bits; a number two names of an enum have; an export that rests on a type not exported; a `match` on what is no enum |
| `T031` `T032` | bytes as what some bytes are not, or an address that is no view's; a result that may not be there, where nothing says what happens then |
| `D001` `D002` `D003` | a `///` on what no other module sees; a name in backticks that is not there; a name without them |
| `X001` `X002` | an example or an `every` in another place, or a line of one that is none of the four; what an example cannot reach |
| `X003` `X004` | an `every` over what cannot be made from nothing; an example that does not hold, or an input for which an `every` does not |
| `T033` | an argument without its name, with another's or out of its order; a name where arguments go by place |
| `T034` | an operation on a `u64x4` that no instruction does to all four |
| `T035` | a range on something other than a whole or fixed number |
| `E001` `E002` `E003` `E004` | a float in simulation; node code in simulation; a type or call no shader has; recursion |
| `E005` `E006` `E007` `E008` | live state in a pass; `corner` outside a vertex; `shown` of what is no state; a `c` function entered by foreign code |
| `E009` `E010` | a fixed convention or `host.sym` outside a program or os module; an effect wider than the interface allows |
| `E011` | a view of a buffer that outlives its function |
| `E012` `E013` | a bare address or a raw operation outside a raw module; `discard` outside a fragment |
| `R001` `R002` `R003` `R004` | a result that may not fit; a divisor that may be zero; the least value over -1; a shift past the width |
| `R005` `R006` `R007` `R008` `R009` `R010` | an index past the table; `clamp`'s bounds crossed; a rounding that may not fit; a count that is no whole constant; a loop without a small bound, or always longer than it; a cost over its interface's bound |
| `R011` `R012` `R013` | an access not proved to lie in a view; a part that may end before it begins; a call that would take a `u64x4` apart |
| `R014` | a fixed square root whose argument may be negative |
| `R015` | an empty range or a write that might exceed the declared bounds |
| `A001` `A002` `A003` `A004` | a value read before it has one; a migrate that misses or repeats a field; a field without a default, or a name of an enum without its number; a constant that is not one |
| `A005` `A006` `A007` `A008` `A009` | `break` outside a loop; code never reached; a path that gives no result; a value without type or start; an interface without its cost bounds |
| `A010` `A011` | a `match` that says nothing for a name of its enum; an `else` after a value that goes on |
| `F001` `F002` `F003` `F004` `F005` | a name given to two fields, members or values; a retired name used; a name over 64 characters; a migrate that never runs; one migrate for two old layouts |
| `W001` `W002` `W003` `W004` | a world without a rate; a rate that does not divide 50400; no such seat or port; no such input |
| `W005` `W006` `W007` `W008` | an input bound to nothing; a budget missing; a budget that cannot be read; a world's or node's module that imports from the OS |
| `W009` `W010` `W011` | a node without its platform; a node's entry or instance that is none; a node's limit missing, out of range or unlike its table |
| `W012` | an import of a declared interface that the plan instances no implementation of, or two |
| `W013` | a raw module in a world or absent from the entry module's list |
