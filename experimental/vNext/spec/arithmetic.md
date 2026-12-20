# Arithmetic

Simulation results must agree bit for bit across machines and back ends.
[Fixed.cs](../bootstrap/Formats/Fixed.cs) supplies constant folding and reference results.
Floats stay outside simulation and state hashes. See [GPU precision](pir.md#6-lowering-to-spir-v).

## 1. Notation

- `raw(x)` is the stored two's-complement integer; `value(x) = raw(x) / S` with `S = 2^62` for `unit64` and `2^16` for `fixed64` and `fixed32`.
- `RNE(n / d)` rounds the exact quotient to the nearest integer. For negative divisors negate both operands first.
  Ties go to the even integer (`RNE(-7 / 2) = -4`, `RNE(-5 / 2) = -2`).
- `S_k(n)` saturates to `[-2^k + 1, 2^k - 1]` for the metre types. `unit64` includes the additional negative endpoint.

Range endpoints are constants in the lane type. Subtract one raw step from an
exclusive upper end, which may itself be one step past the maximum (`u8 in 0..256`).
Check each stored lane after rounding and saturation. With `a: fixed64 in 0..10`,
`a * 0.25 + 7.5` can round to 10.

## 2. Fixed point

| Type | Storage | Raw range | Value range | One ulp |
|---|---|---|---|---|
| `fixed64` | `i64` | `[-(2^63 - 1), 2^63 - 1]` | about ±1.4 × 10^14 | 2^-16 = 0.0000152587890625 |
| `fixed32` | `i32` | `[-(2^31 - 1), 2^31 - 1]` | about ±32768 | 2^-16 |
| `unit64` | `i64` | `[-2^63, 2^63 - 1]` | `[−2, 2)` | 2^-62 |

### Fixed formulas

A name rounds. If `e = from_raw(1)`, then `e * 0.5 + e * 0.5` gives `e`. With
`let half = e * 0.5`, both `half` and `half + half` are zero. This applies to
constants too. In a formula `0.1` is exactly a tenth and `10 * 0.1 == 1`.
At `const k: fixed64 = 0.1` the stored value is 6554 steps.

Each lane stays exact up to a name, field, argument, result, index or variable
divisor, where it rounds to nearest, ties to even, then holds at the type's ends.

These edits assume the same types and inputs, no side effects and enough bits.

- Regroup sums or products freely, including `a * (b * c)`.
- Reorder factors freely and keep each term's sign when reordering a sum.
- Expand or factor a product over a sum without crossing a rounding point.
- Naming a coefficient keeps the answer if it stores exactly (`0.5` does, `0.1` changes).
- Adding or removing a rounding point, or moving a factor across one, can change the answer.

Negation, `abs`, `min`, `max`, `clamp`, either arm of `if` and division by a
constant keep the exact value. A variable divisor must be nonzero after
rounding. In `a * b / c` with variable `c`, the quotient is a result and rounds
once from the exact numerator. Name the divisor before testing it for zero.

Comparisons use exact values. For `==` and `!=` against a stored, nonconstant
value, the compiler must prove that the other side lands on whole raw steps
(`R017`). It checks the reduced step and bounds, including repeated halves.
After `let x = e * 0.5`, give `e * 0.5` a name before testing equality with `x`.
Ordering, comparisons of constants and `v.x * v.x + v.y * v.y == 0` are fine.

`floor`, `round`, fixed conversions and `sqrt` take the exact value. To round
a root between raw steps q and q+1, compare the input in squared steps with
(q + ½)². An exact tie goes to the even step. In `wrap` of a `unit64` formula
keep the low 64 bits after rounding.

Name a decimal with more than nine fractional digits before using it in
a formula. If a calculation needs more than 192 bits including rounding
(`R016`), name a part of it to choose where to round. Three full-width
`fixed64` factors fit. For a cubic Bézier curve, bounding `t` by `0..=1`
lets four factors fit without rounding. Whole numbers and shader floats
retain their own rules.

### Operations on stored values

The two metre types exclude MIN (`FIX01`, `LAY10`). In the table below use `k = 63` or `31` respectively.
For `unit64`, `S_k` instead clamps to the full signed 64-bit range, including −2. Round once before saturation.

| Operation | Exact result, as a raw value |
|---|---|
| `add a b`, `sub a b` | `S_k(raw a + raw b)`, `S_k(raw a - raw b)` |
| `sqrt a` | For `raw(a) ≥ 0`, let `n = raw(a) × S`, `r = isqrt(n)` in unbounded integers. Return `r + 1` iff `n > r × (r + 1)`, else `r`. The half-step square ends in ¼ so ties are impossible. |
| `neg a`, `abs a` | `S_k(-raw a)`, `S_k(abs(raw a))` |
| `mul a b` | `S_k(RNE(raw a × raw b / S))` |
| `div a b` | `S_k(RNE(raw a × S / raw b))`; `b = 0` is refused (`FIX02`) |
| `unit64 × fixed64` in either order | `fixed64` with raw `S_63(RNE(raw a × raw b / 2^62))` |
| `wrap(a + b)`, `wrap(a - b)` on `unit64` | Keep the low 64 bits of the raw sum or difference. Crossing ±2 changes the value by four whole turns. |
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
| `raw` / `unit_raw` | `unit64` ↔ `i64` unchanged |
| `fixed64` → `unit64` / reverse | Prove `−131072 ≤ raw ≤ 131071` and shift left 46 / `RNE(raw / 2^46)` |
| integer `i` → `unit64` | Clamp `i × 2^62` to signed 64 bits |
| `fixed32` → `fixed64` / `fixed64` → `fixed32` | sign-extension (exact) / `S_31(raw)` |
| integer `i` (any width) → `fixed64` / `fixed32` | `S_63(i × 2^16)` / `S_31(i × 2^16)` |
| fixed point → integer `T`, `round` / `floor` | `RNE(raw / S)` / `floor(raw / S)`. The context supplies `T` (default `i64`). Prove the result fits (`R007` in source, `FIX06` in the evaluator) or round to `i64` before `wrap` or `narrow`. |
| `snorm16` `v` → `fixed64` or `fixed32` | `RNE(v × 2^16 / 32767)` with `-32768` read as `-32767` (Vulkan SNORM `max(v / 32767, -1)`, so ±32767 is ±1) |
| decimal literal `d` (`-?[0-9]+(\.[0-9]+)?`) → fixed point | `RNE(d × S)` on the exact decimal; out of range is refused (`FIX03`) |
| fixed point, integer or `snorm16` → `float32` | nearest `float32` to `value` (`max(v / 32767, -1)` for `snorm16`); non-`sim` only, never hashed |

Device axes are quantized to `snorm16` in `[-32767, 32767]` at the tick boundary: `-32768` is never recorded (`INP14`)
or restored (`LAY10`).

### Turns

A turn is one revolution. `Angles` uses `unit64`. Sine and cosine come from one angle in parts of 2^64 of a turn, so
`sincos_half` keeps the fractional part of its input and loses nothing by halving it. The upper two bits are the quarter.
Reflect the rest from the quarter's end in the second and fourth, and set both signs last. The nearest 64th a of a quarter
turn is looked up, with sine and cosine to 2^-63. The rest x, at most π/256 either way, takes
`x − x³/3! + x⁵/5! − x⁷/7!` and `1 − x²/2! + x⁴/4! − x⁶/6!`. Then `sin a cos x ± cos a sin x` gives the sine and
`cos a cos x ∓ sin a sin x` the cosine. `std/angles.puck` says which bits each product keeps. Quarter turns are exact,
and the error stays below two steps of `unit64`.

`of(x,y)` returns none at zero. Put the larger absolute raw coordinate in X and the smaller in Y. Shift both left until X
fills 64 bits. Let i be the nearest whole number to 64 Y / X, from the upper 32 bits of each. Its angle is looked up to
2^-65 of a turn. What is left is the angle of `t = (64 Y − i X) / (64 X + i Y)`, truncated toward zero to 2^-68; the
divisor leaves the lower eight bits of X and Y out. It is `t − t³/3 + t⁵/5 − t⁷/7` over 2π. Round the sum of both angles
to `unit64`. Reflect from 1/4 if |y| > |x|, then from 1/2 if x < 0, then negate if y < 0. Keep the fractional part. The
error stays below two steps of `unit64`.

### Vectors

`Vectors` uses `fixed64` positions and `unit64` directions. The bare names are planar. Append `3` for space, so
`cross` returns a signed area and `cross3` returns a vector. Dot and cross round each output once, after summing
the exact products. `mix` takes the dot with (1−t, t) after clamping t to [0,1].
For magnitude, take the nearest integer square root of the sum of raw squares and
saturate once. Distance is the magnitude of the difference. If a component of the
difference saturates, the distance must saturate too.

`within(a, b, r)` tests r ≥ 0 and the exact sum of squared raw differences ≤ raw(r)².
`unit`, `unit3` and `unit4` return none for zero. The underlying `unit_vector` gives
zero there. Otherwise round each component to the nearest integer to
2^62 x/√n in raw `unit64`, where n is the sum of raw squares. For absolute x choose
q over q+1 iff 2^126 x² ≤ n(2q+1)². This works even if the length would saturate.
Ordinary division by `sqrt(...)` rounds the divisor first.

The [x64 routine](../bootstrap/Compiler/X64/Direction.cs) scales each magnitude
to X = |x| 2^k so their squared sum N is in [2^126, 2^128). Four minimum
lanes give 2^128 before scaling and return four copies of −½ directly.
It estimates R = 2^126/√N from floor(N/2^65) with a binary64 square root and
division. The numerator is 2^93.5 biased down by about 2^−50. Dropping the
fraction loses less than 2^−61 relatively. Conversion, root and division each
round within 2^−53 relatively. Thus the truncated estimate r is below R
with relative error less than 2^−49, including at R = 2^63.

One [Newton correction](https://arxiv.org/abs/2112.14321) adds r(1 − Nr²/2^252)/2.
For relative shortfall e the remaining shortfall is e²(3 − e)/2, below
2^−97. Truncating Nr² to its top pair with two partial products rounded
down loses less than 3·2^−124 in the residual. Keeping 110 fractional bits
there and 47 in the correction, then discarding the bottom word of X times
the correction, costs less than 2^−45 of an output step in total.
Thus Xr/2^64 with the correction is within 2^−34 of the exact lane.
Within 2^−29 of a midpoint the full integer comparison above decides.

### Rotations

A rotation is a right-handed `unit64x4` quaternion (x, y, z, w), w real, within two
steps (2⁻⁶¹) of unit length with components in [−1, 1]. Identity is (0, 0, 0, 1).
Normalization uses the unit-component rule above with four squares.

- `about(axis, turns)` normalizes the axis (none for zero). Reduce the turn to
  [0, 1) before halving, keeping the extra phase bit. Take sine and cosine as above
  at this exact half angle. Normalize (unit axis × sine, cosine).
- `inverse(q)` negates the first three components. `join(a, b)` applies a then b.
  Let p be the Hamilton product b × a, rounding each sum once. Return
  p(3 − |p|²)/2 with one final rounding per lane. Before correction the length
  error is at most six steps including the rounding of p. A length 1 + e becomes
  1 − e²(3 + e)/2, so even after another step of rounding error the bound holds
  again. No component can round past one.
- `turn(q, v)` gives v + 2u × (u × v + wv), u = (x, y, z), rounding once per
  coordinate. The matrix does not divide out a scale factor.
- Neither operation checks length or repairs arbitrary inputs. Outside the
  contract the same arithmetic applies, with two guards. A component outside
  [−1, 1] leaves v unchanged. The Hamilton product wraps after rounding and
  a component outside [−9/8, 9/8] then gives identity. The guard leaves room
  for rounding while keeping the sum of four squares below eight.
- `between(a, b)` normalizes both directions to u and v (none for either zero).
  Let (p, w) be the rounded Hamilton product (u, 0) × (v, 0). For w ≤ 0 normalize
  (p, 1 − w). Otherwise let m = unit(u + v), axis = unit(u × m), and
  c = dot(m, u + v) × 0.5. Normalize (axis × sqrt(max(1 − c², 0)), c).
  Where that axis is undefined, turn halfway about the unit vector along u crossed
  with its least aligned coordinate axis, breaking ties x then y then z.

### Headings

In `Headings` a rotation of the plane is a unit vector (x, y), the direction that positive x is turned to. `join` and `turn` are the complex product as it stands,
rounding each component once. `join` leaves the length unnormalized.

### Places

A `Places.Place` is a point and a unit quaternion. `point_out` turns and then adds, `point_in` subtracts and then turns back, each with the one rounding of `Rotations.turn`.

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

## Reference results

With `initstate = 42` and `initseq = 54`, the first six PCG32 draws in hexadecimal are
`a15c02b7 7b47f409 ba1d3330 83d2f293 bfa4784b cbed606e`. For a world of 32 bytes of `0x11`,
instance `shape` and field path `rng`, seeding gives `state = 0xedfd089d80fcad56` and `inc = 0x848ccab21ab300f3`.

The [fixed-point tables](vectors/README.md) give arithmetic, conversion and refusal examples.
