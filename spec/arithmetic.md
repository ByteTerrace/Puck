# Arithmetic

Simulation results must agree across machines and back ends.
[GPU precision](pir.md#6-lowering-to-spir-v) can vary outside simulation.

## 1. Notation

`raw(x)` is the stored two's-complement integer. The represented value
is `raw(x) / S`, where `1 / S` is one step in the table below.

- `RNE(n / d)` rounds the exact quotient to the nearest integer. For negative divisors negate both operands first.
  Ties go to the even integer (`RNE(-7 / 2) = -4`, `RNE(-5 / 2) = -2`).
- `S_k(n)` clamps to `[-2^k + 1, 2^k - 1]`. For `unit64` the interval also includes `−2^k`.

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

### Fixed formulas

A lane stays exact through sums, products, negation, `abs`, `min`, `max`,
`clamp`, either branch of `if`, constant division and the `sum` of lanes. An `else` behind the whole
changes nothing in that, also where a branch can fail.
Formula limits include the rounding
step. At the finest common scale, the largest magnitude allowed by the
ranges must fit 256 bits. For `floor` and `round`, include 1 as well.

A decimal that is written in a formula has at most nine fractional digits (`R016`). A constant without a type
can have more, and counts as its exact value.
A literal stored directly as a constant, typed binding, argument or result,
or compared with a stored value, can have more. It rounds to the nearest step.

In `+ - * /`, `min`, `max`, comparisons and the limits of `clamp`, an integer
operand in a fixed-point formula contributes its exact value. Its range
must fit within ±(2^47 − 1). Integer subexpressions follow [§3](#3-integers).
See [implicit conversions](lang.md#types-and-literals).

Round at names (except [untyped constants](lang.md#types-and-literals)),
state fields, members, arguments, results and indices
with RNE, then saturate. A `unit64` `wrap` keeps the low 64 bits instead.
An integer and a place with a declared range [do not saturate](lang.md#ranges): there the checker proves that the
number fits. A lane of a stored vector is what that holds. A lane that is taken of a formula, as in
`(v * 3).x` or `(v * 3)[n]`, is [the formula of that lane](../cases/lanes-of-formulas.puck): it does not
round, and `a * (v * 3).x` is `a * (v.x * 3)`. A name without a type takes no formula
of `unit64` that may lie outside of [−2, 2) (`R001`).
When porting code that rounds intermediate products separately, bind each
intermediate with a typed `let` so it rounds before the surrounding expression.

- A divisor made of constants stays constant through `raw` and conversions.
  A `let` divisor is variable even when initialized with a literal.
- A quotient by a variable is RNE of the exact dividend by the exact divisor, rounded once. Neither side rounds in
  front of it: `a / (b * c)` divides by all of `b * c`, also where that is less than half a step. A name rounds, so
  after `let by: fixed64 = b * c` it is the stored `by` that divides.
- A divisor that is a `max`, a `min`, a `clamp` or an `if` of stored numbers and constants can count finer steps than
  its type, as `max(a, 0.0001)` does, since no step is a ten-thousandth. It is still one of its parts, and the quotient
  is that by the part which the divisor takes: a stored number is divided by in one word, and a constant is a factor,
  exactly. The number is the same as that of the division by the whole divisor, and what is asked of the divisor is
  asked of the whole. This goes four choices deep, a `clamp` being two, and takes fixed-point numbers of one lane. A
  product in a part, a part of another type, and a way of an `if` that does more than read and calculate leave the
  divisor whole.
- A variable divisor must be nonzero. A formula is zero only where its exact value is, and a product only where a factor
  is: factors that are proved nonzero prove it. An [`else`](lang.md#failure) answers where one divisor is zero, a
  formula or not. The lanes of a divisor with several are proved.
- Conversions, `floor`, `round` and `sqrt` take exact inputs. Their
  results, like those of `wrap` and `raw`, end the formula. For a root
  between steps q and q+1 compare the input in squared steps with
  (q + ½)², breaking ties to even.
- A quotient by a variable and a `sqrt` of `unit64` are refused where they can lie outside of
  [−2, 2) (`R007`). `sat(...)` around one, or around a sum or a product of `unit64`, says that it saturates
  there, before the rest of the formula goes on: `a * sat(w / u)` is at most twice `a` in magnitude. A `fixed64` result saturates without a word.

A stored value is a name, member, element, a lane of one of these, or the result of a call,
conversion, `sqrt` or variable division. A constant compared with it rounds
to its type, so `x == 0.1` holds after `x = 0.1`. Against a formula the
comparison is exact. `x * y < 0.1` compares with a tenth. An integer
operand contributes its exact value.

For equality or inequality (`==`, `!=`) against a stored nonconstant, a
formula must provably fall on whole raw steps. A constant that no value of
a formula can equal, as in `x + y == 0.1`, is refused (`R017`).

### Operations on stored values

Only `fixed64` and `unit64` have arithmetic operators. A `fixed64` dividend
cannot take a `unit64` divisor. Use k = 31 for `fixed32` and 63 otherwise.
The excluded minimum of either 16-fraction-bit type is no value, and [state](layout.md#8-restore) that has it is refused.
The codes below are those of the checker, for source. Where a step has no result, as a division by zero, the
[evaluator](../src/compiler/evaluator.puck) gives none, and no code.

| Operation | Exact result, as a raw value |
|---|---|
| `add a b`, `sub a b` | `S_k(raw a + raw b)`, `S_k(raw a - raw b)` |
| `sqrt a` | For `raw(a) ≥ 0`, let `n = raw(a) × S`, `r = isqrt(n)` in unbounded integers. Return `r + 1` iff `n > r × (r + 1)`, else `r`. The half-step square ends in ¼ so ties are impossible. |
| `neg a`, `abs a` | `S_k(-raw a)`, `S_k(abs(raw a))` |
| `mul a b` | `S_k(RNE(raw a × raw b / S))` |
| `div a b` | `S_k(RNE(raw a × S / raw b))`; `b = 0` is refused (`R002`) |
| `unit64 × fixed64` in either order | `fixed64` with raw `S_63(RNE(raw a × raw b / 2^62))` |
| `wrap(a + b)`, `wrap(a - b)` on `unit64` | Keep the low 64 bits of the raw sum or difference. Crossing ±2 changes the value by four turns. |
| `min a b`, `max a b` | the smaller, the larger |
| `clamp x lo hi` | `min(max(x, lo), hi)`; `lo > hi` is refused (`R006`) |
| `eq lt le gt ge ne` | scalar comparison of raw values, a `bool` |

On x86, `div` and `idiv` trap if the quotient exceeds the destination range.
A `fixed64` quotient is a division of one word where the ranges put the size of the dividend
below 2^32, and needs no test for the trap where they put it below 2^47 times the least size of
the divisor. A `sqrt` of a number below 2^18 is a root in floating point and nothing else. Any other asks as it runs
where nothing is known, and takes no division for one below 2^31.
A divisor that is a formula counts finer steps than its type and can be long, as a product of two words with up to 127
bits. A quotient whose dividend or divisor, in the steps of the division, may need more than 128 bits asks as it runs
whether each of the two is one word, and is worked out in 256 bits only if one is not. Where one of the two counts
steps of which 2^63 or more are 1, as a product of four `fixed64`, nothing asks and it is worked out in 256 bits.
State ranges where they are true.
Apply operations and conversions lane by lane. See [vector comparisons](lang.md#built-ins).

### Conversions

| From → to | Result |
|---|---|
| `raw` / `from_raw` | `fixed64` to `i64` unchanged / `i64` to `fixed64` with `S_63` |
| `raw` / `unit_from_raw` | `unit64` ↔ `i64` unchanged |
| `raw` / `float32_from_raw` | the 32 bits of a `float32` as a `u32`, and back, unchanged; non-`sim` only |
| [decimal text](../src/std/text/decimals.puck) of any length, with a point and an exponent → any number | `Decimals` returns the exact whole number, `RNE(d × S)` for fixed point, or the nearest number of IEEE 754 with ties to even. Out of range is none. |
| stored `fixed64` → `unit64` / reverse | Source must prove `−131072 ≤ raw ≤ 131071`. [PIR](../src/compiler/evaluator.puck) shifts left 46 and saturates. The reverse gives `RNE(raw / 2^46)`. |
| integer `i` → `unit64` | Source requires `−2 ≤ i ≤ 1` (`R001`). The [evaluator](../src/compiler/evaluator.puck) clamps `i × 2^62` to signed 64 bits. |
| `fixed32` → `fixed64` / `fixed64` → `fixed32` | sign-extension (exact) / `S_31(raw)` |
| integer `i` (any width) → `fixed64` / `fixed32` | `S_63(i × 2^16)` / `S_31(i × 2^16)` |
| fixed point → integer `T`, `round` / `floor` | `RNE(raw / S)` / `floor(raw / S)`. The context supplies `T` (default `i64`). Prove the result fits (`R007`) or round to `i64` before `wrap` or `narrow`. |
| `snorm16` `v` → `fixed64` or `fixed32` | `RNE(v × 2^16 / 32767)` with `-32768` read as `-32767` (Vulkan SNORM `max(v / 32767, -1)`, so ±32767 is ±1) |
| decimal literal `d` (`-?[0-9]+(\.[0-9]+)?`) → fixed point | `RNE(d × S)` on the exact decimal; out of range is refused (`T002`) |
| `fixed64` ↔ [decimal text](../src/std/text/texts.puck) | `Texts.write_fixed64` uses the shortest round-tripping decimal (up to five fractional digits), nearest with ties to even. One raw step prints `0.00002`. `Texts.rounded_fixed64` returns `RNE(value × 10^n) / 10^n` with `n` fractional digits, up to nine. `Texts.parse_fixed64` accepts up to nine fractional digits. |
| `unit64` ↔ [decimal text](../src/std/text/texts.puck) | `Texts.decimal_unit64` does the same with up to 19 fractional digits. `Texts.parse_unit64` accepts as many and returns `RNE(d × 2^62)`. Out of range is refused. |
| fixed point, integer or `snorm16` → `float32` | nearest `float32` to `value` (`max(v / 32767, -1)` for `snorm16`); non-`sim` only, never hashed |

### Turns

[Angles](../src/std/maths/angles.puck) measures full turns counterclockwise
from positive x. Quarter turns give exact sine and cosine. Changing the
approximation elsewhere can alter a replay even within the same error bound.

The identities beside `sincos` check consistency. They do not bound
the error against mathematical sine.

### Vectors

For a `fixed64` or `unit64` vector with raw components x and sum of raw
squares n, `unit_vector` returns zero if n = 0. Otherwise each raw
`unit64` component is RNE(2^62 x / √n), using the exact length even
when storing it would round or saturate.

### Rotations

[Rotations](../src/std/maths/rotations.puck) composes `a` then `b` as
`b * a`. Opposite directions admit many half-turns. For replay, `from_to`
crosses the normalized input with the x axis if `abs(x) <= abs(y)` and
with the y axis otherwise.

## 3. Integers

Signed and unsigned integers have widths of 8, 16, 32, 64, 128 or 256 bits.
[Source expressions](lang.md#operators-and-loops) may use wider intermediates.
The table describes individual operations. See [wide lowering](pir.md#35-integers-of-128-bits-and-longer-ones).

`mul_wide` doubles the width of matching 64- or 128-bit source integers.

Ordinary `add`, `sub` and `mul` require proof that the exact result fits
`[MIN, MAX]` (`R001`). `wrap` reduces modulo 2^w and `sat` saturates to
`[MIN, MAX]`. At the signed minimum, `sat(-x)`, `sat(abs(x))` and `sat(x / -1)` give
`MAX`, and `wrap(-x)` and `wrap(abs(x))` give `MIN`. Source `<<` keeps the low bits. PIR writes
it as `shl` where the exact result is proved to fit and as `shl.wrap` elsewhere.

| Operation | Result |
|---|---|
| `neg a`, `abs a` | exact `-a` and `abs(a)` on signed integers, proved in range (`R001` on `MIN`) |
| `div a b`, `rem a b` | Quotient toward zero and `a - div(a, b) × b`. Reject zero divisors (`R002`) and signed `MIN / -1` (`R003`) outside of `sat`. See [GPU remainder](pir.md#6-lowering-to-spir-v). |
| `min a b`, `max a b`, `clamp x lo hi` | smaller, larger, and `min(max(x, lo), hi)`. The compiler proves `lo ≤ hi` (`R006`). |
| `and or xor not` | bitwise (or logical on `bool`) |
| `shl.wrap a n`, `shr a n` | Keep the low `w` bits after a left shift. Right shifts extend the sign for signed integers and fill with zeros otherwise. Prove `0 ≤ n < w` (`R004`). |
| `rotl a n`, `rotr a n` | Rotate left or right by `n mod w` bits. Both operands are scalar `u32` or both `u64`. Any other type is refused, and for a number `T001` names these two. Turn a `u16` by two shifts, as in `(x << 3) \| (x >> 13)`. |
| `isqrt a` | Return the greatest `r` of the same unsigned type with `r² ≤ a`. The type has at most 128 bits (`T001`). |
| `bswap a` | Reverse bytes in each lane of `u16`, `u32`, `u64` or CPU `u32x4`. |
| `popcount a`, `lzcnt a`, `tzcnt a` | Count ones, leading zeros or trailing zeros in the same unsigned type. Zero gives `0`, `w` or `w` respectively. A source can count the bits of a signed integer, which are those of the unsigned one with the same bits. |
| `eq ne lt le gt ge` | scalar comparison (`bool`), signed or unsigned by type |
| `mul.wide a b` | PIR multiplies matching 64-bit integers exactly in 128 bits. |
| `clmul a b` | The carryless `u64 × u64 → u128` product is the XOR of `a × 2^i` for each set bit `i` of `b`. It is below `2^127`. |
| `crc32 h x` | Update raw `u32` CRC-32C state with `u64 x`, low byte first, without inversion. Start at `r = x xor h`. Repeat `r = (r >> 1) xor (if (r & 1) != 0 then 0x82F63B78 else 0)` 64 times. |
| `hash a … s` | Pack lanes in order into little-endian `u64` words, starting a new word when a piece cannot fit. Booleans take one byte. Both floating zeros encode as zero. `float16` widens to `float32`. `snorm16` contributes four bytes after conversion to `fixed64`. From `h = s` (zero by default), apply [`h = MulCrc.fold_word(word, h)`](../src/std/hashing/mul_crc.puck) per word, including one zero word for empty input. Tables read only the high 32 bits. |
| `rank a` | A `u64` in the order of the type of `a`. Unsigned integers keep their value, `bool` gives 0 or 1, and an enum its number. A type with a sign, also `fixed64` and `unit64`, has the sign bit of its bits turned, and a `fixed32` is widened to `fixed64` before that. So the least signed integer and the least `unit64` give 0, the least `fixed64` gives 1 and the least `fixed32` 2^63 − 2^31 + 1. |
| `bits.deposit a m`, `bits.extract a m` | For matching `u32` or `u64`, deposit sends bit `k` to the `k`th lowest set bit of `m`. Extract reverses the mapping. Other bits are zero. |
| `bits.matrix x m` (`bit_matrix(x, m)`) | For `u64` (and `u64x4`/`u64x8` in PIR), multiplies each byte of `x` by the 8×8 GF(2) bit-matrix in `m`: bit `i` (`0..8`) of output byte `b` is the parity of `(m >> (8 * (7 - i))) & 0xFF` ANDed with byte `b` of `x` (matching `VGF2P8AFFINEQB` with immediate 0). |
| `add.carry a b c`, `sub.borrow a b c`, `mul.carry a b` | Return the low bits of `a + b + c`, `a − b − c` or `a × b` for two `u32`, `i32`, `u64` or `i64` of one type, and whether the exact result falls outside that type. Carry and borrow are `bool` in both directions. |
| widening (`convert T`) | exact sign-extension (signed) or zero-extension (unsigned, including unsigned to wider signed) |
| narrowing (`wrap T`, `narrow T`) | `wrap T` keeps the low `w` bits (also emitted when a plain cast is proved in `T`'s range, `R001`); `narrow T` clamps to `[MIN, MAX]` (`sat(T(x))` in source) |

## 4. Random draws

Each [random draw](lang.md#random-draws) selects one word of [Philox4x32-10](../src/std/procedural/philox.puck)
([Salmon et al., SC11](https://www.thesalmons.org/john/random123/papers/random123sc11.pdf)), which maps a counter
`c = (c0, c1, c2, c3)` and a key `k = (k0, k1)`, all `u32`, to four `u32` words. With `M0 = 0xD2511F53`,
`M1 = 0xCD9E8D57`, `W0 = 0x9E3779B9` and `W1 = 0xBB67AE85`, ten rounds run in order. The first uses `k`; each later
round first adds `(W0, W1)` to `k` modulo 2^32. `hi` and `lo` are the high and low 32 bits of a `u64` product:

```
p0 = M0 × c0;  p1 = M1 × c2
c  = (hi(p1) ^ c1 ^ k0,  lo(p1),  hi(p0) ^ c3 ^ k1,  lo(p0))
```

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
and the instance's oldest [plan key](plan.md#the-rules-section-in-order).
The compiler gives it the source's oldest
name and `begin`, `tick` or the script's oldest name. For a timeless source
the block name is empty. The tick comes from [TickEnv](abi.md#entry-points).
Examples use `SHA-256("example")` and the module name.

The sequential counter faults
before incrementing 2³² − 1. Receiver scripts partition the index by struct
number `k`, giving `j = 65536 k + count`. Count 65535 faults. This permits
65,536 receivers with independent per-tick draws. Timeless draws remain indexed.
