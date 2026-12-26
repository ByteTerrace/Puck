# Arithmetic

Simulation results must agree across machines and compiler back ends.
A change of one bit in a position or a random draw can change the next
tick and every tick after it. [GPU precision](pir.md#6-lowering-to-spir-v)
can vary outside simulation.

Use [fixed formulas](#fixed-formulas) to determine **when** an expression
rounds. The tables for [stored values](#operations-on-stored-values),
[conversions](#conversions) and [integers](#3-integers) specify **which
value** an operation produces. [Random draws](#4-random-draws) describes
how a world can reproduce a particular draw by its index.

## 1. Notation

A fixed-point value is an integer multiplied by a fixed step size.
`raw(x)` is the stored two's-complement integer. Divide it by the scale
`S` to recover the represented value. One step, also called a unit in
the last place (ulp), is `1 / S`. For example, `fixed64` uses
`S = 65,536`, so 1.5 has a raw value of 98,304.

The formulas below use two operations.

- `RNE(n / d)` rounds the exact quotient to the nearest integer. For negative divisors negate both operands first.
  Ties go to the even integer (`RNE(-7 / 2) = -4`, `RNE(-5 / 2) = -2`).
- `S_k(n)` **saturates** the result. It clamps to `[-2^k + 1, 2^k - 1]`. For `unit64` the interval also includes `−2^k`.

For [declared ranges](lang.md#ranges), subtract one raw step from an exclusive
upper end, which may exceed the lane maximum by one step (`u8 in 0..256`).
Check stored lanes after rounding and saturation. A [destination clamp](lang.md#built-ins)
uses stored endpoints. Clamping before or after one rounding gives the same result.

## 2. Fixed point

| Type | Storage | Raw range | Value range | One ulp |
|---|---|---|---|---|
| `fixed64` | `i64` | `[-(2^63 - 1), 2^63 - 1]` | about ±1.4 × 10^14 | 2^-16 = 0.0000152587890625 |
| `fixed32` | `i32` | `[-(2^31 - 1), 2^31 - 1]` | about ±32768 | 2^-16 |
| `unit64` | `i64` | `[-2^63, 2^63 - 1]` | `[−2, 2)` | 2^-62 |

Both `fixed32` and `fixed64` reserve the most negative bit pattern.
Their ranges are symmetric, so the negative of every valid stored value
fits. `unit64` uses all 64 bits. It has much finer steps but a smaller
range, and can represent −2 exactly while +2 lies outside its range.

### Fixed formulas

A **formula** is an expression the compiler can evaluate without rounding
its intermediate values. It treats each component of a vector (a *lane*)
separately. Sums, products, negation, `abs`, `min`, `max`, `clamp`, either
branch of `if`, division by a constant and the `sum` of lanes preserve
that precision. Attaching `else` to the entire expression preserves it
too, even if a branch can fail.

#### Precision limits

[Formula limits](../src/compiler/checker/formulas.puck) include the rounding
step. At the finest common scale, the largest magnitude allowed by the
ranges must fit 256 bits. For `floor` and `round`, include 1 as well.

A decimal written directly in a formula can have at most nine fractional
digits (`R016`). Two other contexts allow more digits.

- An untyped constant contributes its exact value to the formula.
- A literal stored directly in a typed constant, binding, argument or
  result, or compared with a stored value, rounds to the nearest step.

In `+ - * /`, `min`, `max`, comparisons and the limits of `clamp`, an integer
operand in a fixed-point formula contributes its exact value. Its range
must fit within ±(2^47 − 1). Integer subexpressions follow [§3](#3-integers).
See [implicit conversions](lang.md#types-and-literals).

#### Where rounding occurs

Round to nearest, ties to even (RNE), at a named binding, state field,
member, argument, result or index. [Untyped constants](lang.md#types-and-literals)
are the exception. After rounding, saturate the result. A `unit64` `wrap`
keeps the low 64 bits instead. For integers and destinations with a
[declared range](lang.md#ranges), the checker requires proof that the
result fits. An inferred binding cannot take a `unit64` formula that
might fall outside [−2, 2) (`R001`).

For example, let `x` be one raw step of `fixed64`. Storing
`(x * 0.5) * 2` gives one step. If you first store `x * 0.5` in a typed
`fixed64` binding, the half step rounds to zero. Doubling that stored
value gives zero. When porting code, introduce typed bindings wherever
the original arithmetic rounds an intermediate product.

Selecting a lane of a stored vector reads the stored value. Selecting a
[lane of a formula](../cases/lanes-of-formulas.puck), as in `(v * 3).x`
or `(v * 3)[n]`, preserves the formula. For example, `a * (v * 3).x`
has the same precision as `a * (v.x * 3)`.

#### Division and square roots

- A divisor made of constants stays constant through `raw` and conversions.
  A `let` divisor is variable even when initialized with a literal.
  A variable divisor rounds first and must remain nonzero. The numerator
  stays exact until the quotient rounds.
- Conversions, `floor`, `round` and `sqrt` take exact inputs. Their
  results, like those of `wrap` and `raw`, end the formula. For a root
  between steps q and q+1 compare the input in squared steps with
  (q + ½)², breaking ties to even.
- A quotient by a variable and a `sqrt` of `unit64` are refused where they can lie outside of
  [−2, 2) (`R007`). `sat(...)` around one, or around a sum or a product of `unit64`, says that it saturates
  there, before the rest of the formula goes on: `a * sat(w / u)` is at most twice `a`. A `fixed64` result saturates without a word.

#### Comparisons

For comparison, a stored value is a named value, a member, an element,
a lane of any of these or the result of a call, conversion, `sqrt` or
division by a variable. A constant compared with it rounds
to its type, so `x == 0.1` holds after `x = 0.1`. Against a formula the
comparison is exact. `x * y < 0.1` compares with a tenth. An integer
operand contributes its exact value.

When comparing a formula with a stored nonconstant using `==` or `!=`,
the checker must be able to prove that the formula lands on a whole raw
step. It rejects a comparison such as `x + y == 0.1` (`R017`). The sum of
two stored values on the same scale is a whole number of steps, and
exactly one tenth falls between steps.

### Operations on stored values

Only `fixed64` and `unit64` have arithmetic operators. A `fixed64` dividend
cannot take a `unit64` divisor. Use k = 31 for `fixed32` and 63 otherwise.
The excluded minimum of either 16-fraction-bit type gives `FIX01` or `LAY10`.

| Operation | Exact result, as a raw value |
|---|---|
| `add a b`, `sub a b` | `S_k(raw a + raw b)`, `S_k(raw a - raw b)` |
| `sqrt a` | For `raw(a) ≥ 0`, let `n = raw(a) × S`, `r = isqrt(n)` in unbounded integers. Return `r + 1` if `n > r × (r + 1)`. Otherwise return `r`. The half-step square ends in ¼ so ties are impossible. |
| `neg a`, `abs a` | `S_k(-raw a)`, `S_k(abs(raw a))` |
| `mul a b` | `S_k(RNE(raw a × raw b / S))` |
| `div a b` | `S_k(RNE(raw a × S / raw b))`. Reject `b = 0` (`FIX02`) |
| `unit64 × fixed64` in either order | `fixed64` with raw `S_63(RNE(raw a × raw b / 2^62))` |
| `wrap(a + b)`, `wrap(a - b)` on `unit64` | Keep the low 64 bits of the raw sum or difference. Crossing ±2 changes the value by four turns. |
| `min a b`, `max a b` | the smaller, the larger |
| `clamp x lo hi` | `min(max(x, lo), hi)`. Reject `lo > hi` (`FIX04`) |
| `eq lt le gt ge ne` | scalar comparison of raw values, a `bool` |

Apply operations and conversions lane by lane. See
[vector comparisons](lang.md#built-ins).

On x86, the processor raises an exception if the quotient of `div` or
`idiv` exceeds the destination range. A `fixed64` division can omit the
overflow test if the dividend's magnitude is at most 2^31 minus one
`fixed64` step and the divisor is positive. When these conditions hold,
declare ranges that let the compiler prove them.

### Conversions

A raw conversion exposes or reconstructs a bit pattern. A numeric
conversion preserves the represented value subject to the destination's
precision and range. For example, the integer 1 converts to a `fixed64`
with raw value 65,536. The raw value 1 represents only one step.

| From → to | Result |
|---|---|
| `raw` / `from_raw` | `fixed64` to `i64` unchanged / `i64` to `fixed64` with `S_63` |
| `raw` / `unit_from_raw` | `unit64` ↔ `i64` unchanged |
| `raw` / `float32_from_raw` | the 32 bits of a `float32` as a `u32`, and back, unchanged; non-`sim` only |
| [Decimal text](../src/std/text/decimals.puck) of any length, with a point and an exponent → any number | `Decimals` returns the exact integer, `RNE(d × S)` for fixed point or the nearest IEEE 754 value with ties to even. It returns `none` if the value is out of range. |
| stored `fixed64` → `unit64` / reverse | [Source](../src/compiler/checker/fixed.puck) must prove `−131072 ≤ raw ≤ 131071`. [PIR](../src/compiler/evaluator.puck) shifts left 46 and saturates. The reverse gives `RNE(raw / 2^46)`. |
| integer `i` → `unit64` | [Source](../src/compiler/checker/numbers.puck) requires `−2 ≤ i ≤ 1` (`R001`). The [evaluator](../src/compiler/evaluator.puck) clamps `i × 2^62` to signed 64 bits. |
| `fixed32` → `fixed64` / `fixed64` → `fixed32` | sign-extension (exact) / `S_31(raw)` |
| integer `i` (any width) → `fixed64` / `fixed32` | `S_63(i × 2^16)` / `S_31(i × 2^16)` |
| fixed point → integer `T`, `round` / `floor` | `RNE(raw / S)` / `floor(raw / S)`. The context supplies `T` (default `i64`). Prove the result fits (`R007` in source, `FIX06` in the evaluator) or round to `i64` before `wrap` or `narrow`. |
| `snorm16` `v` → `fixed64` or `fixed32` | `RNE(v × 2^16 / 32767)` with `-32768` read as `-32767` (Vulkan SNORM `max(v / 32767, -1)`, so ±32767 is ±1) |
| decimal literal `d` (`-?[0-9]+(\.[0-9]+)?`) → fixed point | `RNE(d × S)` on the exact decimal; out of range is refused (`FIX03`) |
| `fixed64` ↔ [decimal text](../src/std/text/texts.puck) | `Texts.write_fixed64` uses the shortest round-tripping decimal (up to five fractional digits), nearest with ties to even. One raw step prints `0.00002`. `Texts.rounded_fixed64` returns `RNE(value × 10^n) / 10^n` with `n` fractional digits, up to nine. `Texts.parse_fixed64` accepts up to nine fractional digits. |
| `unit64` ↔ [decimal text](../src/std/text/texts.puck) | `Texts.decimal_unit64` writes the shortest round-tripping decimal with up to 19 fractional digits, nearest with ties to even. `Texts.parse_unit64` accepts up to 19 fractional digits and returns `RNE(d × 2^62)`. It rejects out-of-range values. |
| fixed point, integer or `snorm16` → `float32` | nearest `float32` to `value` (`max(v / 32767, -1)` for `snorm16`); non-`sim` only, never hashed |

### Turns

[Angles](../src/std/maths/angles.puck) measures angles in turns,
counterclockwise from the positive x-axis. One turn is a full revolution,
so 0.25 turns points along the positive y-axis. Quarter turns give exact sine and cosine. Changing the
approximation elsewhere can alter a replay even within the same error bound.

The identities beside `sincos` check consistency. They do not bound
the error against mathematical sine.

### Vectors

Normalization preserves a vector's direction and scales its length to
one, subject to rounding. For a `fixed64` or `unit64` vector, let `n` be
the sum of the squares of its raw components. If `n = 0`, `unit_vector`
returns the zero vector. Otherwise, for each raw component `x`, the
resulting raw `unit64` component is `RNE(2^62 × x / √n)`. Use the exact
length even when storing it would round or saturate. For example, a
vector with components 3 and 4 has length 5. The target components are
3/5 and 4/5, each rounded once.

### Rotations

[Rotations](../src/std/maths/rotations.puck) represents a rotation with
a unit quaternion, a four-component value. Multiplication composes
rotations. To apply `a` first and then `b`, compute `b * a`. The order
matters. For opposite directions, a half-turn around any perpendicular
axis gives the requested direction. For replay, `from_to`
crosses the normalized input with the x axis if `abs(x) <= abs(y)` and
with the y axis otherwise.

## 3. Integers

Signed and unsigned integers have widths of 8, 16, 32, 64, 128 or 256 bits.
[Source expressions](lang.md#operators-and-loops) may use wider intermediates.
The table describes individual operations. See [wide lowering](pir.md#35-integers-of-128-bits-and-longer-ones).

Here `w` is the width of the destination in bits and `MIN` and `MAX` are
its endpoints. For example, the sum of 250 and 10 exceeds the range of
`u8`. Wrapping the sum gives 4 and saturating it gives 255. If the exact
product of two matching 64- or 128-bit integers is needed, `mul_wide`
returns a result twice as wide.

Ordinary `add`, `sub` and `mul` require proof that the exact result fits
`[MIN, MAX]` (`FIX06`). `wrap` reduces modulo 2^w and `sat` saturates to
`[MIN, MAX]`. At the signed minimum, `sat(-x)` and `sat(abs(x))` give
`MAX` and wrapping gives `MIN`. Source `<<` keeps the low bits. PIR writes
it as `shl` where the exact result is proved to fit and as `shl.wrap` elsewhere.

| Operation | Result |
|---|---|
| `neg a`, `abs a` | exact `-a` and `abs(a)` on signed integers, proved in range (`FIX06` on `MIN`) |
| `div a b`, `rem a b` | Quotient toward zero and `a - div(a, b) × b`. Reject zero divisors (`FIX02`) and signed `MIN / -1` (`FIX07`). See [GPU remainder](pir.md#6-lowering-to-spir-v). |
| `min a b`, `max a b`, `clamp x lo hi` | smaller, larger, and `min(max(x, lo), hi)`. The compiler proves `lo ≤ hi` (`R006`). |

### Bit operations and comparisons

| Operation | Result |
|---|---|
| `and or xor not` | bitwise (or logical on `bool`) |
| `shl.wrap a n`, `shr a n` | Keep the low `w` bits after a left shift. Right shifts extend the sign for signed integers and fill with zeros otherwise. Prove `0 ≤ n < w` (`FIX08`). |
| `rotl a n`, `rotr a n` | Rotate left or right by `n mod w` bits. Both operands must be scalar `u32` or both `u64`. For other numeric types, `T001` lists the two supported types. To rotate a `u16`, combine two shifts, as in `(x << 3) \| (x >> 13)`. |
| `isqrt a` | Return the greatest `r` of the same unsigned type with `r² ≤ a`. |
| `bswap a` | Reverse bytes in each lane of `u16`, `u32`, `u64` or CPU `u32x4`. |
| `popcount a`, `lzcnt a`, `tzcnt a` | Count ones, leading zeros or trailing zeros in the same unsigned type. Zero gives `0`, `w` or `w` respectively. Source code can also count bits in a signed integer. The operation treats its bit pattern as unsigned. |
| `eq ne lt le gt ge` | scalar comparison (`bool`), signed or unsigned by type |

### Products, checksums and ordering

| Operation | Result |
|---|---|
| `mul.wide a b` | PIR multiplies matching 64-bit integers exactly in 128 bits. |
| `clmul a b` | The carryless `u64 × u64 → u128` product is the XOR of `a × 2^i` for each set bit `i` of `b`. It is below `2^127`. |
| `crc32 h x` | Update raw `u32` CRC-32C state with `u64 x`, low byte first, without inversion. Start at `r = x xor h`. Repeat `r = (r >> 1) xor (if (r & 1) != 0 then 0x82F63B78 else 0)` 64 times. |
| `hash a … s` | [Pack](../src/compiler/checker/hash_steps.puck) lanes in order into little-endian `u64` words, starting a new word when a piece cannot fit. Booleans take one byte. Both floating zeros encode as zero. `float16` widens to `float32`. `snorm16` contributes four bytes after conversion to `fixed64`. From `h = s` (zero by default), apply [`h = MulCrc.fold_word(word, h)`](../src/std/hashing/mul_crc.puck) per word, including one zero word for empty input. Tables read only the high 32 bits. |
| `rank a` | A `u64` in the order of the type of `a`. Unsigned integers keep their value, `bool` gives 0 or 1, and an enum its number. A type with a sign, also `fixed64` and `unit64`, has the sign bit of its bits turned, so its least value gives 0. |

### Bit placement, overflow and conversions

| Operation | Result |
|---|---|
| `bits.deposit a m`, `bits.extract a m` | For matching `u32` or `u64`, deposit sends bit `k` to the `k`th lowest set bit of `m`. Extract reverses the mapping. Other bits are zero. |
| `add.carry a b c`, `sub.borrow a b c`, `mul.carry a b` | Use matching `u32`, `i32`, `u64` or `i64` operands. Return the low bits of `a + b + c`, `a − b − c` or `a × b`, and a `bool` indicating whether the exact result falls outside that type. The carry or borrow input `c` also has type `bool`. |
| widening (`convert T`) | exact sign-extension (signed) or zero-extension (unsigned, including unsigned to wider signed) |
| narrowing (`wrap T`, `narrow T`) | `wrap T` keeps the low `w` bits (also emitted when a plain cast is proved in `T`'s range, `FIX06`); `narrow T` clamps to `[MIN, MAX]` (`sat(T(x))` in source) |

## 4. Random draws

A [random source](lang.md#random-draws) uses a counter and a key to
compute a block of four words. The index selects both the block and the
word inside it. With the same source, world, instance, block of code and
tick, indices 0 through 3 select the first block's four words. Index 4
selects word 0 of the next block. Computing index 4 requires no earlier
draws.

### Computing a block

Each [random draw](lang.md#random-draws) selects one word of [Philox4x32-10](../src/std/procedural/philox.puck)
([Salmon et al., SC11](https://www.thesalmons.org/john/random123/papers/random123sc11.pdf)), which maps a counter
`c = (c0, c1, c2, c3)` and a key `k = (k0, k1)`, all `u32`, to four `u32` words. With `M0 = 0xD2511F53`,
`M1 = 0xCD9E8D57`, `W0 = 0x9E3779B9` and `W1 = 0xBB67AE85`, ten rounds run in order. The first uses `k`; each later
round first adds `(W0, W1)` to `k` modulo 2^32. `hi` and `lo` are the high and low 32 bits of a `u64` product:

```
p0 = M0 × c0;  p1 = M1 × c2
c  = (hi(p1) ^ c1 ^ k0,  lo(p1),  hi(p0) ^ c3 ^ k1,  lo(p0))
```

### Selecting a word

A draw at index `j` takes word `j & 3` of the block that `c` and `k` give. `dN` and `eN` are the little-endian `u32`
words `N` of `d` and `e`:

```
d = SHA-256(tag("puck.draw.v1") ‖ world[32] ‖ str(instance))     -- the node, once per plan and world
e = SHA-256(tag("puck.source.v1") ‖ str(source) ‖ str(block))    -- the compiler
k = (d0 ^ e0, d1 ^ e1),  s = d2 ^ e2
each tick:  c = (j >> 2, low32(tick), high32(tick), s)      for j in u32
timeless:   c = (low32(j >> 2), high32(j >> 2), 0, s)       for j in u64
```

[Origins](../src/std/contracts/origins.puck) makes both. The node gives it the [WorldId](input.md#1-identities)
and the instance's oldest [plan key](plan.md#the-sim-section-in-order).
The [compiler](../src/compiler/checker/draws.puck) gives it the source's oldest
name and `begin`, `tick` or the script's oldest name. For a timeless source
the block name is empty. The tick comes from [TickEnv](abi.md#entry-points).
Examples use `SHA-256("example")` and the module name.

### Sequential and indexed draws

The [sequential counter](../src/compiler/checker/draws.puck) faults
before incrementing 2³² − 1. Receiver scripts partition the index by struct
number `k`, giving `j = 65536 k + count`. Count 65535 faults. This permits
65,536 receivers with independent per-tick draws. Timeless draws remain indexed.

The draws themselves are Philox, by [Drawn](../src/compiler/drawn.puck).
