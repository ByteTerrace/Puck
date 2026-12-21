# A `let` without a type: its type from its operands

A note for judges; nothing is built. It replaces the note on "B with a guard". Measured on the tip of 2026-12-20, evening, with the one
rule on exact width (`steam-one-rule`) in.

**The rule.** A `let` without a type takes its type from its operands' types alone, never from their ranges. `+` and `-` of two whole
types, and `*`, give the next width up that holds both: signed for `-`, and signed when either operand is. So `u32 - u32` is `i64`,
`u64 * u64` is `u128` and `i32 + u32` is `i64`. `+` of two unsigned types gives the next unsigned width. Ranges decide only whether it is
accepted: the value must fit the type the rule chose. A `let` of anything else (a call, a conversion, a single name) keeps today's type.
Tightening a range upstream then never changes a type, a refusal elsewhere, what `wrap` gives or how lanes pack. That was the owner's
objection to "the narrowest type that holds the value", which would make `let d = n - 9` an `i8`.

## The 45 twins

Split by `let d = …`, with `n: u32 in 0..=9`:

- **Accepted, with the one piece's value** (`d` is `i64`). These are the comparisons, `abs`, `min`, `clamp` into its place, a branch,
  `wrap(d)`, `wrap(d * d)`, `sat`, an index and `i32(d)`. So are the four that mix in fixed point (`d * 0.5 == -3`), the sum past
  `u32` (`big + big` is `u64`), the product past 64 bits (`far * far` is `u128`) and `let … else`.
- **A quotient, a rest, `>>` or `&` of `d`** is signed `i64` arithmetic, which is what the one piece means at exact width:
  `(n - 9) / 4 == -1` holds both ways. So B's guard on unsigned differences is not needed; the judges found it contradicting today's
  acceptance, and with a signed type it goes.
- **Refused at the place where it does not fit**, as the one piece is: `return d` as `u32`, `take(v = d)`, `S(m = d)`, the end of a `for`
  and `u64(d)`.
- **Accepted where the one piece is refused**: `return d` as `i32`, `var v = d`, `(d | 1)`, `d << 1` and `n - s` (`u32 - i32` is `i64`).
  A split that adds an answer is allowed; one that changes an answer is not.

## The wrap example: where a type could change an answer

At `n = 3`, `wrap((n - 9) / 2)` is 2147483645: the one piece wraps in `u32` first. With `d: i64`, `wrap(d / 2)` gives -3, and as `u32`
4294967293. `>> 1` is the same. `wrap(n - 9)` and `wrap(d * d)` agree, since the low bits of `+ - *` do not depend on the width. So the
rule needs one refusal: inside `wrap`, `/`, `%` and `>>` of a name whose `let` widened it are refused, with a help to convert first
(`wrap(u32(d) / 2)`) or to drop the `let`. The extraction law (below) holds every split to this; its plant is this example.

## u128, lanes, shaders

- **u128 and i128** have no wider type. A `let` of them keeps its type and must fit, as today.
- **Lanes** widen lane by lane: `u32x4 - u32x4` is `i64x4`. Packed.cs packs only `u32x4` and `u64x4`, so `i64x4` runs lane by lane,
  about four times the work of `u32x4`, and `u64x4 * u64x4` as `u128x4` is eight 64-bit lanes. The type says so, and the price board
  shows it. The author narrows with a conversion where the range allows.
- **Shaders** have no 64-bit integers to rely on, so a `let` there keeps today's rule: it must fit its operands' type.

## What an author sees

The type is written nowhere, but it is fixed by the operands. Hover and `puckc ask` show it with its range: `d: i64 (u32 - u32), -9..=0`.
A refusal names the place that needs a type and the type the `let` took, as `d` is `i64` and `take` wants `u32`. The cost is visible as
the type is. A function that widens a hot vector shows up on `puckc prices`, and `puckc ask` with machine code shows the scalar lanes.

## Laws

- **Extraction**, built now: for each twin and each formula of front/formulas, every whole-number sub-expression moved into a `let`
  before its statement must give the same value on the cases, or be refused; never another answer.
- **Width**: the type of a `let` without a type never depends on a range. The same body under narrower parameter ranges gives the
  same types.
