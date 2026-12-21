# Dividing by what the code knows: constants, and values fixed at load

A note for judges. Nothing in it is built. The measurements come from [divide.py](zen4/divide.py) on the Deck's clock: on the Steam
Machine (Zen 4) at tip ae17d7e006 with `steam-zen4-probe`, and on the Deck (Zen 2, processor 3), 20 quiet rounds each.

**What I propose.**
1. A constant divisor is already handled, and needs one addition: `x % c == 0` should test through the inverse of `c`.
2. A divisor fixed at load should become a value that carries its reciprocal, built once with one 128/64 division and used with a multiply.
3. The price model should take a division's quotient width from the code's ranges, not from three fixed numbers.

None of the three changes a result, a format or a hash.

## What is built

A constant divisor gets Granlund and Montgomery at every width:
- 32- and 64-bit words use the round-up multiplier, with the 65-bit add fixup where no 64-bit multiplier fits, and powers of two become
  shifts (`X64/Emitter.cs` `DivideConstant`).
- 128-bit dividends get a 128-bit multiplier searched against the dividend's range, not its width (`X64/Quotients.cs` `ByConstant`).
- Fixed formulas multiply by N/D rounded up, or divide a u128 by d (`Lower/Formulas.cs` `ByFraction`, `ByPair`).
- A divisor whose range is one value counts as a constant, and `div` and `rem` of the same operands share one computation.

`x86/programs`, `x86/forms` and `front/formulas` hold all of it to BigInteger judges. Module number inputs are constants too: a
nondefault `input` specializes the image ([plan.md](../spec/plan.md)), so `input hz: u32 = 60` already divides by multiplying.

Everything else divides with `div`.

## What it costs

Cycles of one division, chain / flood. The chain includes the `or` that keeps the number wide (1 cycle).

| u64 by | Zen 4 | Zen 2 (the Deck) |
|---|---:|---:|
| `div r64` by 10 (64-bit quotient) | 16 / 10.2 | 44 / 44 |
| `div r64` by 2^61 + 1 (2-bit quotient) | 10 / 7.6 | 15 / 15 |
| multiply by m, then shift (by 10) | 6 / 4.3 | 6 / 5.2 |
| multiply by m, the add fixup (by 7) | 9 / 8.0 | 9 / 9.0 |
| remainder by 10: the quotient, then `imul`, `sub` | 10 / 9.4 | 10 / 10 |
| `x % 7 == 0` by the inverse: `imul`, `cmp` | 6 / 4.4 | 6 / 5.4 |
| `x % 7 == 0` by `div` | 13 / 10.0 | 14 / 14 |
| 128/64 `div`, 64-bit quotient (`rates.share`: i128 by `hz`) | 18 / 13.0 | 45 / 45 |
| 128/64 `div` for a reciprocal: 2^(64+s) / d | 14 / 8.3 | 26 / 26 |

The multiplier wins at every divisor on both cores. On the Deck it wins by up to seven times. The Deck's divider is not pipelined:
its flood equals its chain, so divisions in independent streams queue behind one another there and gain nothing from being independent.

## 1. A remainder compared with zero

`x % c == 0` lowers today through the quotient: multiply, shift, `imul`, `sub`, test. For an odd `c`, the test is
`x · c⁻¹ mod 2^64 ≤ ⌊(2^64 − 1) / c⌋`, which is one `imul` and one `cmp`. For an even `c = 2^k · o`, rotate right by k first.

The sources are Granlund and Montgomery 1994, §9, and Lemire, Kaser and Kurz, *Faster remainder by direct computation*, 2019. It
costs 6 cycles in the chain against 10 to 13 through the remainder, and nothing about the result changes.

Signed `x` tests `(x · c⁻¹ + q) mod 2^64 ≤ 2q` with `q = ⌊(2^63 − 1) / c⌋` (Warren, *Hacker's Delight*, §10-17; checked over the whole i64 range against Python's integers for c from 3 to 2^63 − 25). The selector already sees `rem` against a
constant beside a comparison with zero, so this is a selector rule plus a law case in `x86/programs`.

What the judges asked of it, now part of the rule:
- **Edge divisors.** `|c| = 1` is always divisible, so the test is a constant. A power of two `2^k` tests the low k bits with an `and`,
  which is cheaper still. A negative `c` tests `|c|`.
- **A signed even divisor `2^k · o`.** The low k bits must be zero, and the signed test above applies to the odd part. A rotate is not
  enough when `x` is negative.
- **Widths.** Below 64 bits the test runs in 32-bit `imul` and `cmp`. At 128 bits the inverse is taken mod 2^128, and the low product
  costs three multiplies. That is still below the quotient path, but measure it before it lands.
- **A remainder used beyond the test.** Where the remainder's value is also read, it keeps today's path. The test only replaces a remainder
  whose single use is the comparison with zero.

## 2. A divisor fixed at load

These divide every tick by a value that does not change for the run:
- std: `rates.share` divides `total / i128(hz)` (a 128/64 `div`), `springs.ticked` divides `radians / i64(hz)`, and
  `presents.publish` divides by a stride.
- The old gallery does the same: `brake / rateHz`, `% galleryCount` with `galleryCount = length(galleryCatalog)`, and
  `% length(lookToyPiers)`. Its authors hoisted `2π · Hz / rateHz` by hand.

When the value can be a module `input`, it already divides by multiplying. When it cannot, because it is a length of load-time data, a
value worked out in `begin`, or an argument, there are three ways to go. The judges split between A and C. The lead asked that a
measurement settle it, not a vote.

**The measurement.** A loop of N divisions by one divisor, below 2^16 so that the quotients are long, timed three ways:
[invariant.py](zen4/invariant.py) on the Deck's clock, checked against Python's integers, with a planted generator mistake caught. The
three ways:
- **P:** `div` in the loop, as today.
- **C:** libdivide's branch-free generator at the loop's entry (`lzcnt`, one 128/64 `div`), then a multiply in the loop.
- **A:** the reciprocal made before the call and loaded at entry.

Cycles of one call on Zen 4 ([invariant-zen4.txt](zen4/invariant-zen4.txt)), chain and flood alike:

| N | P (div) | C (made at entry) | A (loaded) |
|---:|---:|---:|---:|
| 1 | 7.97 | 12.15 | 3.35 |
| 2 | 15.91 | 13.58 | 5.56 |
| 4 | 31.80 | 21.41 | 10.23 |
| 16 | 127.18 | 67.98 | 40.17 |
| 64 | 508.61 | 179.98 | 166.72 |

What it shows:
- The multiply costs 2.6 to 2.8 cycles a division in the loop, against 8 for `div`. The Deck's `div` takes 44.
- C pays about 9 to 13 cycles at the loop's entry, so it wins from the second division of each entry.
- A wins at every N. It gains over C only that entry cost, which matters only where each entry divides once.

**The verdict.** C and A cover different code, so both are wanted, in this order:
- **C first:** a loop within a call. It is automatic, and it takes the gain wherever a loop divides twice or more.
- **A next:** a divisor fixed across calls, where there is no loop to hoist from, such as `rates.share`'s `/ hz` once a tick.
- **B** waits for A to have users.

**A. A divisor value in std (recommended).**
- `let per = Wholes.divisor(hz)` builds `Divisor { d: u64 in 1.., m: u64, shift: u8, add: bool }`. It uses the generator of
  Granlund and Montgomery (libdivide's branch-free form): `lzcnt`, one 128/64 `div` and a compare, about 14 to 18 cycles here.
- `Wholes.divide(x, per)` and `Wholes.modulo(x, per)` multiply.
- It can live in state, computed in `begin`, or in a `let` before a loop.
- It needs no language, format or ABI change. A world that stores one adds four fields to its own state, and nothing of the engine's.
- It pays from the second division on Zen 4 (14 + 6 + 6 against 16 + 16), and from the first on the Deck (26 + 6 against 44).
- For `rates.share`, the same type carries the reciprocal for 2-by-1 division of Möller and Granlund (*Improved division by invariant
  integers*, 2011). That is two multiplies and at most two corrections against a 128/64 `div` of 18 cycles on Zen 4 and 45 on the
  Deck. I have not measured it yet.

**B. The same as a built-in.** Writing `x / per` would read better, and the checker would know `per`'s range: nonzero, and the quotient's
bounds from `d`'s. It is worth it if A reads badly in the gallery's code. It is a language change, so it waits until A has users.

**C. The compiler hoists by itself.** A counted loop that divides by a name whose value does not change inside it builds the
reciprocal before the loop, when the loop turns at least twice for each entry (measured above), or when the price model says so.
That needs no author action. It needs invariance facts (`Lower/Facts.cs` has bounds only), and it emits A's code.

Fixed point: a variable divisor rounds first, and the numerator stays exact to 192 bits ([arithmetic.md](../spec/arithmetic.md)). RNE
needs the remainder, which is one `imul` and a compare more than the quotient. A's 2-by-1 form covers numerators up to 128 bits, and
192-bit ones stay with `Divide`.

Lanes: no division packs today (`Packed.cs`). A reciprocal would make u32 lanes divisible with `vpmuludq` on both targets, and u64
lanes below 2^52 with IFMA on Zen 4. That is unmeasured and future work.

## 3. What a division is priced at

`Assembler.Divide` records a fixed usual quotient width: 5, 10 or 32 bits for 32-bit, 64-bit and 128/64 divisions. The divider's
time follows the quotient on both cores: 9 + bits / 8 on Zen 4 and 13.5 + bits / 2 on Zen 2, both measured. Zen 2's fit holds the
Deck's rows within a cycle, where the model's 12 + bits / 2 reads about 1.5 low. The selector has the
dividend's and divisor's ranges (`Quotients.cs` `Bound`), so the quotient has at most `bits(max |x|) − bits(min |d|) + 1` bits.

The proposal: price from that bound, and keep the fixed width only where a range says nothing. This is behind the three divisions
that the board prices low (`align_down`, `floor_divide`, `floor_modulo`, [zen4](zen4/README.md)). It changes prices, not code. The
board law will move, and `spec/prices.txt` with it.

What the judges asked, now part of it:
- **The longest** takes the full quotient the ranges allow.
- **The usual** takes the bound, capped by it.
- **Where a `usual` block runs:** Usuals records the mean quotient bits of its cases, and the usual price takes those in place of the
  fixed 5, 10 and 32.
- **Narrower divisions:** 8- and 16-bit divisions and `isqrt`'s Newton step get widths of their own, not the 32-bit row's.
- **The cores' fits:** 9 + bits / 8 for Zen 4 and 13.5 + bits / 2 for Zen 2 go in with this, both measured.

## Laws

- **1:** cases in `x86/programs` for `x % c == 0` and `!= 0` at both signs and every width, against BigInteger.
  - Divisors: ±1, powers of two, signed even ones, and the extremes of each width.
  - Adversarial dividends: multiples of c and their neighbours, the minimum, and the maximum.
  - The plant is an inverse off by one bit, which fails them.
- **2C:** a loop with an invariant divisor gives `div`'s answers, at every divisor 1 to 2^16 and at the extremes. The plant is the
  generator's dropped `+ 1`, which invariant.py's check already catches.
- **2A:** a std law. `divide` and `modulo` must agree with `/` and `%` for every divisor 1 to 2^16, at powers of two and their
  neighbours, and at 2^64 − 1, over seeded random numerators, with the u128 form beside them. The plant is `m − 1`: in the probe's
  check, 19,878 of 200,000 quotients by 10 go wrong.
- **3:** `prices/board`, with `spec/prices.txt` written again, and the zen4 table of model against machine run again.

## Where this stopped

- Zen 2's `Divide` stays (12, 2, 2) until proposal 3: the Deck's fit, 13.5 + bits / 2, goes in with it.
- The 2-by-1 reciprocal (A's 128-bit form) is not measured.
- C is measured on Zen 4 only. The Deck runs invariant.py unchanged.
- The 128-bit inverse test is not measured. B is sketched.
