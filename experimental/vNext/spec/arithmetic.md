# Arithmetic

Simulation results must agree bit for bit across machines and back ends.
Floats stay outside simulation and state hashes. See [GPU precision](pir.md#6-lowering-to-spir-v).

## 1. Notation

- `raw(x)` is the stored two's-complement integer. Use `value(x) = raw(x) / S` with `S = 2^62` for `unit64` and `2^16` for `fixed64` and `fixed32`.
- `RNE(n / d)` rounds the exact quotient to the nearest integer. For negative divisors negate both operands first.
  Ties go to the even integer (`RNE(-7 / 2) = -4`, `RNE(-5 / 2) = -2`).
- `S_k(n)` saturates to `[-2^k + 1, 2^k - 1]` for the metre types. `unit64` includes the additional negative endpoint.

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

Each lane stays exact through sums, products, negation, `abs`, `min`,
`max`, `clamp`, either branch of `if`, division by a constant and the `sum`
of lanes.
Inside a formula a decimal literal allows nine fractional digits (`R016`). Stored as
it stands, as a constant, a typed `let`, an argument or a result, it may have any
number and rounds to the nearest step. Intermediates including
rounding must fit 192 bits at the finest shared step, using the largest
magnitude the ranges permit, and the number 1 too for `floor` and `round`
(`R016`).

In `+ - * /`, `min`, `max`, comparisons and the limits of `clamp`, an integer
operand in a fixed-point formula contributes its exact value. Its range
must fit within ±(2^47 − 1). Integer subexpressions follow [§3](#3-integers).
See [implicit conversions](lang.md#types-and-literals).

Round at names (except [untyped constants](lang.md#types-and-literals)),
state fields, members, extracted lanes, arguments, results and indices
with RNE, then saturate. A `unit64` `wrap` keeps the low 64 bits instead.

- A divisor made of constants stays constant through `raw` and conversions.
  A `let` divisor is variable even when initialized with a literal.
  A variable divisor rounds first and must remain nonzero. The numerator
  stays exact until the quotient rounds.
- Conversions, `floor`, `round` and `sqrt` take exact inputs. Their
  results, like those of `wrap` and `raw`, end the formula. For a root
  between steps q and q+1 compare the input in squared steps with
  (q + ½)², breaking ties to even.

Comparisons are exact. For equality or inequality (`==`, `!=`) against a
stored nonconstant, the other side must provably fall on whole raw steps.

### Operations on stored values

Only `fixed64` and `unit64` have operators. Division of `fixed64`
by `unit64` is forbidden. Use k = 31 for `fixed32`,
63 otherwise. The excluded metre minimum gives
`FIX01` or `LAY10`.

| Operation | Exact result, as a raw value |
|---|---|
| `add a b`, `sub a b` | `S_k(raw a + raw b)`, `S_k(raw a - raw b)` |
| `sqrt a` | For `raw(a) ≥ 0`, let `n = raw(a) × S`, `r = isqrt(n)` in unbounded integers. Return `r + 1` iff `n > r × (r + 1)`, else `r`. The half-step square ends in ¼ so ties are impossible. |
| `neg a`, `abs a` | `S_k(-raw a)`, `S_k(abs(raw a))` |
| `mul a b` | `S_k(RNE(raw a × raw b / S))` |
| `div a b` | `S_k(RNE(raw a × S / raw b))`; `b = 0` is refused (`FIX02`) |
| `unit64 × fixed64` in either order | `fixed64` with raw `S_63(RNE(raw a × raw b / 2^62))` |
| `wrap(a + b)`, `wrap(a - b)` on `unit64` | Keep the low 64 bits of the raw sum or difference. Crossing ±2 changes the value by four turns. |
| `min a b`, `max a b` | the smaller, the larger |
| `clamp x lo hi` | `min(max(x, lo), hi)`; `lo > hi` is refused (`FIX04`) |
| `eq lt le gt ge ne` | scalar comparison of raw values, a `bool` |

Guard `div`/`idiv` when the quotient could exceed 64 bits.
Vectors apply arithmetic and conversions lane by lane, broadcasting
scalar operands. Comparisons take scalars, or vectors inside
[`all` and `any`](lang.md#built-ins).

### Conversions

| From → to | Result |
|---|---|
| `raw` / `from_raw` | `fixed64` to `i64` unchanged / `i64` to `fixed64` with `S_63` |
| `raw` / `unit_raw` | `unit64` ↔ `i64` unchanged |
| stored `fixed64` → `unit64` / reverse | Prove `−131072 ≤ raw ≤ 131071` and shift left 46 / `RNE(raw / 2^46)` |
| integer `i` → `unit64` | Clamp `i × 2^62` to signed 64 bits |
| `fixed32` → `fixed64` / `fixed64` → `fixed32` | sign-extension (exact) / `S_31(raw)` |
| integer `i` (any width) → `fixed64` / `fixed32` | `S_63(i × 2^16)` / `S_31(i × 2^16)` |
| fixed point → integer `T`, `round` / `floor` | `RNE(raw / S)` / `floor(raw / S)`. The context supplies `T` (default `i64`). Prove the result fits (`R007` in source, `FIX06` in the evaluator) or round to `i64` before `wrap` or `narrow`. |
| `snorm16` `v` → `fixed64` or `fixed32` | `RNE(v × 2^16 / 32767)` with `-32768` read as `-32767` (Vulkan SNORM `max(v / 32767, -1)`, so ±32767 is ±1) |
| decimal literal `d` (`-?[0-9]+(\.[0-9]+)?`) → fixed point | `RNE(d × S)` on the exact decimal; out of range is refused (`FIX03`) |
| `fixed64` → decimal text ([`Texts.put_fixed`](../src/std/texts.puck)) | the fewest fractional digits, at most 5, whose decimal reads back by the row above, and the nearest of them, ties to even: 2^-16 prints `0.00002`. [`Texts.fixed`](../src/std/texts.puck) reads up to 9 fractional digits by that row |
| fixed point, integer or `snorm16` → `float32` | nearest `float32` to `value` (`max(v / 32767, -1)` for `snorm16`); non-`sim` only, never hashed |

### Turns

[Angles](../src/std/angles.puck) defines the exact table entries, products
and shifts for simulation. Substituting a different approximation can
change replay even within the error bound. Sine, cosine and direction angle
err by less than two `unit64` steps. Quarter turns are exact.
`sincos_half` halves the fractional turn without discarding the half step.

### Vectors

For a `fixed64` or `unit64` vector with raw components x and sum of raw
squares n, `unit_vector` returns zero if n = 0. Otherwise each raw
`unit64` component is RNE(2^62 x / √n), using the exact length even
when storing it would round or saturate.

### Rotations

A rotation is a right-handed `unit64x4` quaternion (x, y, z, w), w real, within two
steps (2⁻⁶¹) of unit length with components in [−1, 1]. Identity is (0, 0, 0, 1).
Use [unit normalization](#vectors) before passing arbitrary quaternions to
[Rotations](../src/std/rotations.puck). Neither `turn` nor `join` checks length.

- `join(a, b)` applies a then b. Round each component of the Hamilton
  product b × a once, wrapping to get p. Return p(3 − |p|²)/2 with one
  final rounding per lane. A component of p outside [−9/8, 9/8] gives identity.
- `turn(q, v)` gives v + 2u × (u × v + wv), u = (x, y, z), rounding once
  per coordinate. A component of q outside [−1, 1] leaves v unchanged.
- At a half turn `between` must choose the same axis on every machine.
  Cross the first unit direction with its least aligned coordinate axis,
  breaking ties x then y then z.

## 3. Integers

Signed and unsigned integers have width w of 8, 16, 32, 64 or 128 bits.
In comparisons, indices and slice endpoints, the operators of
[exact width](lang.md#operators-and-loops) also accept mixed integer types.
Shaders must prove each intermediate fits its type. See
[checked arithmetic](lang.md#failure) for expressions before `else`.

Ordinary `add`, `sub` and `mul` require proof that the exact result fits
`[MIN, MAX]` (`FIX06`). `wrap` reduces modulo 2^w and `sat` saturates to
`[MIN, MAX]`. At the signed minimum, `sat(-x)` and `sat(abs(x))` give
`MAX` and wrapping gives `MIN`. Source `<<` keeps the low bits. PIR writes
it as `shl` where the exact result is proved to fit and as `shl.wrap` elsewhere.

| Operation | Result |
|---|---|
| `neg a`, `abs a` | exact `-a` and `abs(a)` on signed integers, proved in range (`FIX06` on `MIN`) |
| `div a b`, `rem a b` | quotient truncated toward zero and `a - div(a, b) × b`; `b = 0` (`FIX02`) and signed `MIN / -1` (`FIX07`) are refused; GPU code forbids signed `rem` (`spec/frame.md` §2) |
| `min a b`, `max a b`, `clamp x lo hi` | smaller, larger, and `min(max(x, lo), hi)`. The compiler proves `lo ≤ hi` (`R006`). |
| `and or xor not` | bitwise (or logical on `bool`) |
| `shl.wrap a n`, `shr a n` | low `w` bits of `a × 2^n`, and arithmetic (signed) or logical (unsigned) right shift; `n ∈ [0, w - 1]` proved (`FIX08`) |
| `rotl a n`, `rotr a n` | For scalar `u32` or `u64` operands of one type, let `m = n mod w`. Left rotation gives the low `w` bits of `a × 2^m` plus `floor(a / 2^(w − m))`. Right rotation rotates left by `w − m`. |
| `isqrt a` | on any unsigned integer, the greatest integer `r` with `r² ≤ a`, of the same type |
| `bswap a` | on `u16`, `u32`, `u64`, and CPU `u32x4` (lane by lane): reverses each element's bytes |
| `popcount a`, `lzcnt a`, `tzcnt a` | one-bit count, leading zeros, trailing zeros on any unsigned integer, returning the same type (for zero, 0, w, w) |
| `eq ne lt le gt ge` | scalar comparison (`bool`), signed or unsigned by type |
| `mul.wide a b` | exact `u64 × u64 → u128` or `i64 × i64 → i128` |
| `clmul a b` | carryless product `u64 × u64 → u128` (XOR of `a × 2^i` over set bits `i` of `b`, `< 2^127`) |
| `crc32 h x` | `u32 × u64 → u32`: CRC-32C's state `h` after the eight bytes of `x`, lowest first. With `r = x xor h`, 64 times: `r = floor(r / 2)`, then `xor 0x82F63B78` when `r` was odd. Nothing is inverted before or after |
| `bits.deposit a m`, `bits.extract a m` | on `u32` or `u64`, one type: bit `k` of `a` goes to the `k`-th lowest set bit of `m`, other bits clear; or the bit under the `k`-th lowest set bit of `m` goes to bit `k`, higher bits clear |
| `add.carry a b c`, `sub.borrow a b c` | on `u64` with `bool` carry/borrow in and out: low 64 bits of `a ± b ± c`, and whether `a + b + c ≥ 2^64` or `a - b - c < 0` |
| widening (`convert T`) | exact sign-extension (signed) or zero-extension (unsigned, including unsigned to wider signed) |
| narrowing (`wrap T`, `narrow T`) | `wrap T` keeps the low `w` bits (also emitted when a plain cast is proved in `T`'s range, `FIX06`); `narrow T` clamps to `[MIN, MAX]` (`sat(T(x))` in source) |

## 4. Streams

A `stream` (`spec/layout.md` §2) is a 16-byte PCG32-XSH-RR generator: `u64 state` then `u64 inc` (`inc` odd). With
`u64` arithmetic modulo 2^64 and `M = 6364136223846793005`:

```
old   = state;  state = old × M + inc
x     = u32(((old >> 18) ^ old) >> 27)    -- keep the low 32 bits
r     = u32(old >> 59)
next  = (x >> r) | (x << ((32 - r) & 31))    -- rotate on u32
```

Seed each stream at genesis or when migration adds it. Use the [field path](layout.md#5-field-identity-and-lineage) in
`d = SHA-256(tag("puck.stream.v1") ‖ world[32] ‖ str(instance key) ‖ str(field path))`, `initstate = u64le(d[0..8])`,
`initseq = u64le(d[8..16])`:

```
inc   = (initseq << 1) | 1
state = ((0 × M + inc) + initstate) × M + inc
```

## Reference results

With `initstate = 42` and `initseq = 54`, the first six PCG32 draws in hexadecimal are
`a15c02b7 7b47f409 ba1d3330 83d2f293 bfa4784b cbed606e`. For a world of 32 bytes of `0x11`,
instance `shape` and field path `rng`, seeding gives `state = 0xedfd089d80fcad56` and `inc = 0x848ccab21ab300f3`.

The [fixed-point tables](vectors/README.md) give arithmetic, conversion and refusal examples.
