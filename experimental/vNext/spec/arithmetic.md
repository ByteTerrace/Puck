# Arithmetic

The one normative rule for simulation arithmetic (choice 7). Every value that reaches simulation state is computed by
these rules, bit for bit, on every machine and by every back end. The reference evaluator is
`bootstrap/Formats/Fixed.cs` (`Puck.Formats.Fixed`, `Puck.Formats.Int`, `Puck.Formats.Pcg32`); the compiler's constant
folder is that evaluator, and P1's gate runs emitted x86-64 against it on the vectors below and on random operands.
Presentation (`f32`, `f16`) is IEEE-754 and is not covered here: it never reaches a hash. Because every result
here is exact and defined without reference to a machine, the same rule gives the same bits on x86-64 now and on
AArch64 later: it is what keeps state hashes equal across instruction sets as well as operating systems. The rounding is
IEEE 754's roundTiesToEven applied to exact rationals; the stream is O'Neill's PCG32-XSH-RR (pcg-random.org).

## 1. Notation

- `raw(x)` is the two's-complement integer a value is stored as; `value(x) = raw(x) / 2^16` for both fixed types.
- `RNE(n / d)` for integers `n` and `d > 0` is the integer nearest to the exact quotient; when the quotient lies exactly
  halfway between two integers, the even one. This is round to nearest, ties to even, applied to the exact rational,
  never to an intermediate that was already rounded or truncated. Negative ties go to even too: `RNE(-7 / 2) = -4`,
  `RNE(-5 / 2) = -2`.
- `S_k(n)` saturates an exact integer to the symmetric range `[-(2^k - 1), 2^k - 1]`.

## 2. `fixed` (Q48.16) and `fixed32` (Q16.16)

| Type | Storage | Raw range | Value range | One ulp |
|---|---|---|---|---|
| `fixed` | `i64` | `[-(2^63 - 1), 2^63 - 1]` | about ±1.4 × 10^14 | 2^-16 = 0.0000152587890625 |
| `fixed32` | `i32` | `[-(2^31 - 1), 2^31 - 1]` | about ±32768 | 2^-16 |

The range is **symmetric**: the raw pattern `i64.MinValue` (`i32.MinValue` for `fixed32`) is not a value. No operation
produces it, so negation and absolute value are exact and total. An operand holding it is refused (`FIX01`); a state
restore that finds it in a fixed field is refused the same way (`spec/layout.md` §8).

Every operation takes the **exact** mathematical result of its operands' values, rounds it once with `RNE` where it is
not already a multiple of 2^-16, then saturates. With `k = 63` for `fixed` and `k = 31` for `fixed32`:

| Operation | Exact result, as a raw value |
|---|---|
| `add a b` | `S_k(raw a + raw b)` |
| `sub a b` | `S_k(raw a - raw b)` |
| `neg a` | `-raw a` (always in range) |
| `abs a` | `|raw a|` (always in range) |
| `mul a b` | `S_k(RNE(raw a × raw b / 2^16))` |
| `div a b` | `S_k(RNE(raw a × 2^16 / raw b))`; `b = 0` is refused (`FIX02`): the compiler proves divisors non-zero |
| `min a b`, `max a b` | the smaller, the larger |
| `clamp x lo hi` | `min(max(x, lo), hi)`; `lo > hi` is refused (`FIX04`) |
| `eq lt le gt ge ne` | the comparison of raw values, a `bool` |

Division by `-1 ulp` and every other large quotient saturates; there is no `MIN / -1` fault for fixed types, because
the result is the exact quotient saturated. The emitted code must not use a bare `idiv` where the quotient can exceed
64 bits (the attack on X 6 measured the fault): the vectors include such quotients.

Vectors of fixed types (`vec2<fixed>`, `vec3<fixed32>`, ...) apply each operation to each component independently.
`mul` and `div` of a vector by a scalar apply the scalar to each component.

### Conversions

| From → to | Result |
|---|---|
| `fixed32` → `fixed` | the same raw value, sign-extended (exact) |
| `fixed` → `fixed32` | `S_31(raw)` |
| integer `i` (any width) → `fixed` | `S_63(i × 2^16)` |
| integer `i` → `fixed32` | `S_31(i × 2^16)` |
| `fixed` or `fixed32` → integer, `round` | `RNE(raw / 2^16)`, as `i64` (always in range for `fixed`) |
| `fixed` or `fixed32` → integer, `floor` | `floor(raw / 2^16)`, as `i64` |
| `snorm16` `v` → `fixed` or `fixed32` | `RNE(v × 2^16 / 32767)`, with `-32768` read as `-32767`: Vulkan's SNORM rule (`value = max(v / 32767, -1)`, Vulkan 1.3, "Fixed-Point Data Conversions"), so full deflection is exactly ±1 |
| decimal literal `d` → `fixed` | `RNE(d × 2^16)` on the exact decimal; a result outside the raw range is refused (`FIX03`) |
| decimal literal `d` → `fixed32` | the same, against `fixed32`'s range |
| `fixed` → `f32` (presentation only) | the `f32` nearest `value`; not hashed, so not normative across machines |

A device axis is quantized to `snorm16` by the `os` module at the tick boundary, clamped to `[-32767, 32767]` so that one
value has one encoding in `TickInput`: `-32768` is never recorded (`INP14`) and never held in state (`LAY10`); form A's "stick components normalized to −1 through 1" are these values. The literal
grammar is `-?[0-9]+(\.[0-9]+)?`; `0.004` is raw 262 (`262.144` rounds down) and `0.9` is raw 58982.

## 3. Integers

`i8 i16 i32 i64 i128 u8 u16 u32 u64 u128`, two's complement, with width `w`. Each arithmetic operation comes in three forms; the
language spells them `a + b`, `wrap(a + b)` and `sat(a + b)` (`lang.md` §4), PIR names them (`spec/pir.md`):

| Form | Meaning |
|---|---|
| plain `add sub mul` | the exact result, which the compiler has **proved** in range. The evaluator refuses a plain operation whose exact result is out of range (`FIX06`): a proof that failed is a compiler defect, never a wrap |
| `.wrap` | the exact result modulo 2^w, as two's complement |
| `.sat` | the exact result clamped to the type's range `[MIN, MAX]` (integers are not symmetric) |

| Operation | Result |
|---|---|
| `div a b` | the exact quotient truncated toward zero; `b = 0` is refused (`FIX02`); signed `MIN / -1` is refused (`FIX07`): the compiler proves `b ≠ -1` or `a ≠ MIN` |
| `rem a b` | `a - div(a, b) × b` (the sign of `a`), with `div`'s preconditions; GPU code may not use a signed `rem` at all (`spec/frame.md`) |
| `and or xor not` | bitwise |
| `shl a n` | the low `w` bits of `a × 2^n`; `n` must be in `[0, w - 1]` (`FIX08`, proved by the compiler) |
| `shr a n` | arithmetic for signed types, logical for unsigned; `n` in `[0, w - 1]` (`FIX08`) |
| `rotl a n`, `rotr a n` | on `u32` and `u64`, `n` of the same type: with `m = n mod w`, `rotl` is the low `w` bits of `a × 2^m`, plus `floor(a / 2^(w - m))`; `rotr a n` is `rotl a (w - m)`. Any `n` has a meaning |
| `bswap a` | on `u16`, `u32` and `u64`: the value whose bytes are `a`'s in the other order |
| `popcount a` | on `u32` and `u64`: the number of one bits |
| `lzcnt a`, `tzcnt a` | on `u32` and `u64`: the zero bits above the highest one, and below the lowest; `w` when `a = 0` |
| `eq ne lt le gt ge` | signed or unsigned comparison by the type |
| `mul.wide a b` | the exact product of two `u64` as a `u128`, or of two `i64` as an `i128`; neither can overflow |
| `clmul a b` | the product of two `u64` without carries, as a `u128`: the exclusive or of `a × 2^i` over every bit `i` that is one in `b`. It is below 2^127 |
| `crc32 h x` | a `u32` of a `u32` and a `u64`: CRC-32C's state `h` after the eight bytes of `x`, the lowest first. With `r = x xor h`, 64 times: `r = floor(r / 2)`, then `xor 0x82F63B78` when `r` was odd. Nothing is inverted before or after |
| `add.carry a b c` | on `u64`, with a `bool` in and a `bool` out: the low 64 bits of `a + b + c`, and whether the sum is 2^64 or more |
| `sub.borrow a b c` | the low 64 bits of `a - b - c`, and whether the difference is below 0 |
| widening `i32 → i64`, `u16 → u32`, ... | exact: sign-extension for signed, zero-extension for unsigned |
| narrowing | only `.wrap` (the low bits) or `.sat` (clamped); a plain narrowing is a proved one (`FIX06` if not) |

`bool` is one byte, `0` or `1`; any other byte is not a `bool`.

128 bits is the widest integer. It holds the product of two words, which nothing narrower does, and longer numbers are made
of words by `mul.wide`, `add.carry` and `sub.borrow`. The last two are Rust's `carrying_add` and `borrowing_sub` and the
processor's `adc` and `sbb`. The evaluator (`bootstrap/Formats/Fixed.cs`, `Int`) takes every exact result in integers without
a bound.

## 4. Streams

A `stream` (`spec/layout.md` §2) is a PCG32-XSH-RR generator: 16 bytes, `u64 state` then `u64 inc`, `inc` always odd.
All arithmetic below is on `u64` modulo 2^64; `M = 6364136223846793005`.

**Draw** (`next`, a `u32`):

```
old   = state
state = old × M + inc
x     = u32(((old >> 18) ^ old) >> 27)        -- the low 32 bits
r     = u32(old >> 59)
next  = (x >> r) | (x << ((32 - r) & 31))       -- rotate right by r, on u32
```

**Seed**, once, when the field first exists (genesis, or a migration that adds it): with `d = SHA-256(tag("puck.stream.v1")
‖ world[32] ‖ str(instance key) ‖ str(field path))` (`spec/README.md` for `tag` and `str`; the field path is
`spec/layout.md` §5's), `initstate = u64le(d[0..8])`, `initseq = u64le(d[8..16])`:

```
inc   = (initseq << 1) | 1
state = 0;  state = state × M + inc            -- one step
state = state + initstate
state = state × M + inc                        -- one step
```

This is the PCG reference's `pcg32_srandom_r` with those two numbers, so a stream seeded with `initstate = 42`,
`initseq = 54` draws `0xa15c02b7, 0x7b47f409, 0xba1d3330, ...` (the reference's own demonstration values; vector
`stream.txt`).

## Refusals

| Code | Text (the evaluator's, filled in) |
|---|---|
| `FIX01` | `{raw} is not a {type} value: the range is symmetric and MIN is excluded; whatever produced it saturated wrongly, so saturate to ±(2^{k} - 1)` |
| `FIX02` | `division by zero: the divisor of {op} must be proved non-zero; guard it with 'if b != 0' or divide by a constant` |
| `FIX03` | `literal {text} is outside {type}'s range ±{max}; write a smaller literal or use 'fixed'` |
| `FIX04` | `clamp's lower bound {lo} is above its upper bound {hi}; swap the bounds` |
| `FIX06` | `{op} on {type} overflows: the exact result {n} is outside [{min}, {max}]; prove the range, or write {op}.wrap or {op}.sat` |
| `FIX07` | `{type} MIN / -1 overflows; prove the divisor is not -1 or the dividend is not MIN, or use div.sat` (open: `div.sat` is not an operation) |
| `FIX08` | `shift count {n} is outside [0, {w - 1}] for {type}; mask the count or prove its range` |

## Vectors

[`fixed/`](vectors/README.md#fixed): one law per file, every line a case; [`vectors/README.md`](vectors/README.md) gives the line grammar. Each operation has its
ties in both directions and signs, its saturation at both ends, its extremes and its widths' edges, and each refusal code a line.
Law `fixed/rational-agrees` checks the evaluator against an independent exact-rational implementation over 200,000 seeded random operand pairs.
