# Arithmetic

Every value that reaches simulation state is computed by these exact, machine-independent rules, bit for bit across
operating systems, instruction sets and back ends. The reference evaluator (`bootstrap/Formats/Fixed.cs`:
`Puck.Formats.Fixed`, `Int`, `Pcg32`) is also the compiler's constant folder and the oracle for emitted code. Floats
(`float32`, `float16`) are IEEE 754, never enter simulation or state hashes, and follow `spec/pir.md` §6 on the GPU. Rounding
is IEEE 754 `roundTiesToEven` on exact rationals; streams are O'Neill's PCG32-XSH-RR.

## 1. Notation

- `raw(x)` is the stored two's-complement integer; `value(x) = raw(x) / 2^16` for both fixed types.
- `RNE(n / d)` rounds the exact quotient to the nearest integer. For negative divisors negate both operands first.
  Ties go to the even integer (`RNE(-7 / 2) = -4`, `RNE(-5 / 2) = -2`).
- `S_k(n)` saturates an exact integer to `[-2^k + 1, 2^k - 1]`.

## 2. `fixed64` (Q48.16) and `fixed32` (Q16.16)

| Type | Storage | Raw range | Value range | One ulp |
|---|---|---|---|---|
| `fixed64` | `i64` | `[-(2^63 - 1), 2^63 - 1]` | about ±1.4 × 10^14 | 2^-16 = 0.0000152587890625 |
| `fixed32` | `i32` | `[-(2^31 - 1), 2^31 - 1]` | about ±32768 | 2^-16 |

The range is symmetric: `i64.MinValue` (`i32.MinValue` for `fixed32`) is excluded (`FIX01`, and `LAY10` on restore in
`spec/layout.md` §8), so `neg` and `abs` are exact and total. Every operation takes the exact result on operand values,
rounds once with `RNE` when not a multiple of 2^-16, then saturates (`k = 63` for `fixed64`, `31` for `fixed32`):

| Operation | Exact result, as a raw value |
|---|---|
| `add a b`, `sub a b` | `S_k(raw a + raw b)`, `S_k(raw a - raw b)` |
| `sqrt a` | For `raw(a) ≥ 0`, let `n = raw(a) × 65536`, `r = isqrt(n)` in unbounded integers. Return `r + 1` iff `n > r × (r + 1)`, else `r`. The half-step square ends in ¼ so ties are impossible. |
| `neg a`, `abs a` | `-raw a`, `abs(raw a)` |
| `mul a b` | `S_k(RNE(raw a × raw b / 2^16))` |
| `div a b` | `S_k(RNE(raw a × 2^16 / raw b))`; `b = 0` is refused (`FIX02`) |
| `min a b`, `max a b` | the smaller, the larger |
| `clamp x lo hi` | `min(max(x, lo), hi)`; `lo > hi` is refused (`FIX04`) |
| `eq lt le gt ge ne` | scalar comparison of raw values, a `bool` |

Large quotients (including division by `-1 ulp`) saturate instead of faulting, so emitted code must guard `div`/`idiv`
when the quotient can exceed 64 bits. Vectors apply arithmetic, `min`, `max`, `clamp` and conversions lane by lane,
broadcasting a scalar operand across lanes; comparisons (`eq` through `ne`) take scalars only.

### Conversions

| From → to | Result |
|---|---|
| `raw` / `from_raw` | `fixed64` to `i64` unchanged / `i64` to `fixed64` with `S_63` |
| `fixed32` → `fixed64` / `fixed64` → `fixed32` | sign-extension (exact) / `S_31(raw)` |
| integer `i` (any width) → `fixed64` / `fixed32` | `S_63(i × 2^16)` / `S_31(i × 2^16)` |
| `fixed64` or `fixed32` → integer `T`, `round` / `floor` | `RNE(raw / 2^16)` / `floor(raw / 2^16)`. The context supplies `T` (default `i64`). Prove the result fits (`R007` in source, `FIX06` in the evaluator) or round to `i64` before `wrap` or `narrow`. |
| `snorm16` `v` → `fixed64` or `fixed32` | `RNE(v × 2^16 / 32767)` with `-32768` read as `-32767` (Vulkan SNORM `max(v / 32767, -1)`, so ±32767 is ±1) |
| decimal literal `d` (`-?[0-9]+(\.[0-9]+)?`) → `fixed64` / `fixed32` | `RNE(d × 2^16)` on the exact decimal; out of range is refused (`FIX03`) |
| `fixed64`, `fixed32`, integer or `snorm16` → `float32` | nearest `float32` to `value` (`max(v / 32767, -1)` for `snorm16`); non-`sim` only, never hashed |

Device axes are quantized to `snorm16` in `[-32767, 32767]` at the tick boundary: `-32768` is never recorded (`INP14`)
or restored (`LAY10`).

### Turns

A turn is one revolution. Take the low 16 raw bits of a `fixed64` angle as `p`, even for a
negative angle. `Angles.sin` returns the nearest integer to `65536 sin(2πp/65536)` as raw
`fixed64`. `Angles.cos` uses the same rule with phase `(p + 16384) mod 65536`.
The implementation reflects one quarter wave and evaluates the degree-17 Taylor
polynomial with 48 fractional bits. Every phase rounds to the same integer as the real sine.
The nearest half-step is more than 0.000005 raw units away.

For `Angles.of(v = (x, y))` zero has no angle. Otherwise take absolute raw values and
put the larger in X, smaller in Y. Compute this first octant in Q48 turns, with
S = 2^48. Use the first matching row:

| Condition | Base | Numerator | Denominator |
|---|---:|---:|---:|
| 4Y ≤ X | 0 | Y | X |
| 4Y ≥ 3X | S/8 | Y − X | X + Y |
| otherwise | 20770547670515 | 2Y − X | 2X + Y |

Let t be S times the ratio truncated toward zero and z = floor(t²/S). For j from 9
through 0 start with p = 0 and set p = RNE((−1)^j S / (2π(2j+1))) + floor(pz/S).
Take floor((base + floor(pt/S) + 2^31) / 2^32). Reflect from 16384 if |y| > |x|,
then from 32768 if x < 0, then negate if y < 0. Keep the low 16 bits. This polynomial
defines the answer even arbitrarily close to a rounding boundary.

### Vectors

`Vectors` uses `fixed64` lanes. The bare names are planar. Append `3` for space, so
`cross` returns a signed area and `cross3` returns a vector. Dot and cross round each output once, after summing
the exact products. `mix` takes the dot with (1−t, t) after clamping t to [0,1].
For magnitude, take the nearest integer square root of the sum of raw squares and
saturate once. Distance is the magnitude of the difference. If a component of the
difference saturates, the distance must saturate too.

`unit` returns none for zero. Otherwise round each raw component x to the nearest
integer to 65536x/√n where n is the sum of raw squares, even if the length itself
would saturate. For absolute x, choose the smaller of two candidates q and q+1
iff x² ≤ floor(n(2q+1)²/2^34). Splitting n at bit 34 keeps that comparison exact.

### Rotations

In `Rotations` a rotation is a unit `fixed64x4` quaternion (x, y, z, w), w real, right-handed. The
identity is (0, 0, 0, 1). Use the unit-component rule above for normalization, with
four squares for quaternions. The following operations take unit quaternions, including
the rounded results they produce.

- `about(axis, turns)` normalizes the axis (none for zero). Reduce the turn to
  [0, 1) before halving, keeping the extra phase bit. Take sine and cosine as above
  at this exact half angle. Normalize (unit axis × sine, cosine).
- `inverse(q)` negates the first three components. `join(a, b)` applies a then b.
  Normalize the Hamilton product b × a after rounding each four-term sum once.
- `turn(q, v)` computes q × (v, 0) × conjugate(q) divided by the sum of squares
  of q. Round each of the three coordinates only at the end. This division removes
  the scale error of a rounded unit quaternion.
- `between(a, b)` normalizes both directions to u and v (none for either zero).
  For nonnegative dot, normalize (u × v, 1 + dot). Otherwise take the unit axis
  along u × unit(u + v), and normalize (axis × magnitude(u − v), magnitude(u + v)).
  Where that axis is undefined, turn halfway about the unit vector along u crossed
  with its least aligned coordinate axis, breaking ties x then y then z.

## 3. Integers

`i8 i16 i32 i64 i128 u8 u16 u32 u64 u128`, two's complement of width `w` (128 bits is the widest integer), and `bool`
(one byte, `0` or `1`). Binary `add`, `sub` and `mul` have three modes (`a + b`, `wrap(a + b)` and `sat(a + b)` in
`lang.md` §4; plain, `.wrap` and `.sat` in `spec/pir.md`): plain requires the exact result proved in `[MIN, MAX]`
(`FIX06`), `.wrap` reduces modulo 2^w, and `.sat` clamps to `[MIN, MAX]`.

| Operation | Result |
|---|---|
| `neg a`, `abs a` | exact `-a` and `abs(a)` on signed integers, proved in range (`FIX06` on `MIN`) |
| `div a b`, `rem a b` | quotient truncated toward zero and `a - div(a, b) × b`; `b = 0` (`FIX02`) and signed `MIN / -1` (`FIX07`) are refused; GPU code forbids signed `rem` (`spec/frame.md` §2) |
| `min a b`, `max a b`, `clamp x lo hi` | smaller, larger, and `min(max(x, lo), hi)`. The compiler proves `lo ≤ hi` (`R006`). |
| `and or xor not` | bitwise (or logical on `bool`) |
| `shl a n`, `shr a n` | low `w` bits of `a × 2^n`, and arithmetic (signed) or logical (unsigned) right shift; `n ∈ [0, w - 1]` proved (`FIX08`) |
| `rotl a n`, `rotr a n` | For scalar `u32` or `u64` operands of one type, let `m = n mod w`. Left rotation gives the low `w` bits of `a × 2^m` plus `floor(a / 2^(w − m))`. Right rotation rotates left by `w − m`. |
| `isqrt a` | on `u64`, the greatest integer `r` with `r² ≤ a`, also a `u64` |
| `bswap a` | on `u16`, `u32`, `u64`, and CPU `u32x4` (lane by lane): reverses each element's bytes |
| `popcount a`, `lzcnt a`, `tzcnt a` | on scalar `u32` or `u64`: one-bit count, leading zeros, trailing zeros (zero has no one bits and `w` leading and trailing zeros) |
| `eq ne lt le gt ge` | scalar comparison (`bool`), signed or unsigned by type |
| `mul.wide a b` | exact `u64 × u64 → u128` or `i64 × i64 → i128` |
| `clmul a b` | carryless product `u64 × u64 → u128` (XOR of `a × 2^i` over set bits `i` of `b`, `< 2^127`) |
| `crc32 h x` | `u32 × u64 → u32`: CRC-32C's state `h` after the eight bytes of `x`, lowest first. With `r = x xor h`, 64 times: `r = floor(r / 2)`, then `xor 0x82F63B78` when `r` was odd. Nothing is inverted before or after |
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

Seed the field once, at genesis or on addition by migration. Use the path in `layout.md` §5 and compute
`d = SHA-256(tag("puck.stream.v1") ‖ world[32] ‖ str(instance key) ‖ str(field path))`, `initstate = u64le(d[0..8])`,
`initseq = u64le(d[8..16])`:

```
inc   = (initseq << 1) | 1
state = ((0 × M + inc) + initstate) × M + inc
```

## Refusals

| Code | Text |
|---|---|
| `FIX01` | `{raw} is not a {type} value: the range is symmetric and MIN is excluded; whatever produced it saturated wrongly, so saturate to ±(2^{k} - 1)` |
| `FIX02` | `division by zero: the divisor of {op} must be proved non-zero; guard it with 'if b != 0' or divide by a constant` |
| `FIX03` | `literal {text} is outside {type}'s range ±{max}; write a smaller literal or use 'fixed64'` |
| `FIX04` | `clamp's lower bound {lo} is above its upper bound {hi}; swap the bounds` |
| `FIX05` | `sqrt needs a nonnegative argument` |
| `FIX06` | `{op} on {type} overflows: the exact result {n} is outside [{min}, {max}]; prove the range, or write {op}.wrap or {op}.sat` |
| `FIX07` | `{type} MIN / -1 overflows; prove the divisor is not -1 or the dividend is not MIN` |
| `FIX08` | `shift count {n} is outside [0, {w - 1}] for {type}; mask the count or prove its range` |

## Reference results

With `initstate = 42` and `initseq = 54`, the first six PCG32 draws in hexadecimal are
`a15c02b7 7b47f409 ba1d3330 83d2f293 bfa4784b cbed606e`. For a world of 32 bytes of `0x11`,
instance `shape` and field path `rng`, seeding gives `state = 0xedfd089d80fcad56` and `inc = 0x848ccab21ab300f3`.

The [fixed-point tables](vectors/README.md) give arithmetic, conversion and refusal examples.
