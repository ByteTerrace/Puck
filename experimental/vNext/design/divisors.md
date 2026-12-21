# Dividing by what the code knows: constants, and values fixed at load

A note for judges. Nothing in it is built. The measurements were taken on the Steam Machine (Zen 4) at tip ae17d7e006, with
`steam-zen4-probe`, using [divide.py](zen4/divide.py) on the Deck's clock. The Deck's column is the price model's Zen 2 divider until
the Deck runs the same probe.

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

## What it costs (Zen 4)

Cycles of one division. The chain row includes the `or` that keeps the number wide, which takes 1 cycle.

| u64 by | chain | flood |
|---|---:|---:|
| `div r64` by 10 (64-bit quotient) | 16 | 10.2 |
| multiply by m, then shift (by 10) | 6 | 4.3 |
| multiply by m, the add fixup (by 7) | 9 | 8.0 |
| remainder by 10: the quotient, then `imul`, `sub` | 10 | 9.4 |
| `x % 7 == 0` by the inverse: `imul`, `cmp` | 6 | 4.4 |
| `x % 7 == 0` by `div` | 13 | 10.0 |
| 128/64 `div`, 64-bit quotient (`rates.share`: i128 by `hz`) | 18 | 13.0 |
| 128/64 `div` for a reciprocal: 2^(64+s) / d | 14 | 8.3 |

The Deck's divider costs 12 + quotient bits / 2 cycles in the model, so up to 44 for a 64-bit quotient. That is where a reciprocal pays
most. Its `mul` is 3 to 4 cycles, as here.

## 1. A remainder compared with zero

`x % c == 0` lowers today through the quotient: multiply, shift, `imul`, `sub`, test. For an odd `c`, the test is
`x · c⁻¹ mod 2^64 ≤ ⌊(2^64 − 1) / c⌋`, which is one `imul` and one `cmp`. For an even `c = 2^k · o`, rotate right by k first.

The sources are Granlund and Montgomery 1994, §9, and Lemire, Kaser and Kurz, *Faster remainder by direct computation*, 2019. It
costs 6 cycles in the chain against 10 to 13 through the remainder, and nothing about the result changes.

Signed `x` tests `(x · c⁻¹ + q) mod 2^64 ≤ 2q` with `q = ⌊(2^63 − 1) / c⌋` (Warren, *Hacker's Delight*, §10-17; checked over the whole i64 range against Python's integers for c from 3 to 2^63 − 25). The selector already sees `rem` against a
constant beside a comparison with zero, so this is a selector rule plus a law case in `x86/programs`.

## 2. A divisor fixed at load

These divide every tick by a value that does not change for the run:
- std: `rates.share` divides `total / i128(hz)` (a 128/64 `div`), `springs.ticked` divides `radians / i64(hz)`, and
  `presents.publish` divides by a stride.
- The old gallery does the same: `brake / rateHz`, `% galleryCount` with `galleryCount = length(galleryCatalog)`, and
  `% length(lookToyPiers)`. Its authors hoisted `2π · Hz / rateHz` by hand.

When the value can be a module `input`, it already divides by multiplying. When it cannot, because it is a length of load-time data, a
value worked out in `begin`, or an argument, there are three ways to go. I recommend the first; the third would be its lowering later.

**A. A divisor value in std (recommended).**
- `let per = Wholes.divisor(hz)` builds `Divisor { d: u64 in 1.., m: u64, shift: u8, add: bool }`. It uses the generator of
  Granlund and Montgomery (libdivide's branch-free form): `lzcnt`, one 128/64 `div` and a compare, about 14 to 18 cycles here.
- `Wholes.divide(x, per)` and `Wholes.modulo(x, per)` multiply.
- It can live in state, computed in `begin`, or in a `let` before a loop.
- It needs no language, format or ABI change. A world that stores one adds four fields to its own state, and nothing of the engine's.
- It pays from the second division here (14 + 6 + 6 against 16 + 16), and from the first on the Deck.
- For `rates.share`, the same type carries the reciprocal for 2-by-1 division of Möller and Granlund (*Improved division by invariant
  integers*, 2011). That is two multiplies and at most two corrections against a 128/64 `div` of 18 cycles here and up to 44 on the
  Deck. I have not measured it yet.

**B. The same as a built-in.** Writing `x / per` would read better, and the checker would know `per`'s range: nonzero, and the quotient's
bounds from `d`'s. It is worth it if A reads badly in the gallery's code. It is a language change, so it waits until A has users.

**C. The compiler hoists by itself.** A counted loop that divides by a name whose value does not change inside it could build the
reciprocal before the loop, when the price model says the loop turns often enough. That needs no author action. It needs invariance
facts (`Lower/Facts.cs` has bounds only) and a price threshold, and it would emit A's code.

Fixed point: a variable divisor rounds first, and the numerator stays exact to 192 bits ([arithmetic.md](../spec/arithmetic.md)). RNE
needs the remainder, which is one `imul` and a compare more than the quotient. A's 2-by-1 form covers numerators up to 128 bits, and
192-bit ones stay with `Divide`.

Lanes: no division packs today (`Packed.cs`). A reciprocal would make u32 lanes divisible with `vpmuludq` on both targets, and u64
lanes below 2^52 with IFMA on Zen 4. That is unmeasured and future work.

## 3. What a division is priced at

`Assembler.Divide` records a fixed usual quotient width: 5, 10 or 32 bits for 32-bit, 64-bit and 128/64 divisions. The divider's
time follows the quotient on both cores: 9 + bits / 8 on Zen 4 (now measured) and 12 + bits / 2 on Zen 2. The selector has the
dividend's and divisor's ranges (`Quotients.cs` `Bound`), so the quotient has at most `bits(max |x|) − bits(min |d|) + 1` bits.

The proposal: price from that bound, and keep the fixed width only where a range says nothing. This is behind the three divisions
that the board prices low (`align_down`, `floor_divide`, `floor_modulo`, [zen4](zen4/README.md)). It changes prices, not code. The
board law will move, and `spec/prices.txt` with it.

## Laws

- **1:** cases in `x86/programs` for `x % c == 0` and `!= 0` at both signs and every width, against BigInteger. The plant is an inverse
  off by one bit, which fails them.
- **2A:** a std law. `divide` and `modulo` must agree with `/` and `%` for every divisor 1 to 2^16, at powers of two and their
  neighbours, and at 2^64 − 1, over seeded random numerators, with the u128 form beside them. The plant is `m − 1`: in the probe's
  check, 19,878 of 200,000 quotients by 10 go wrong.
- **3:** `prices/board`, with `spec/prices.txt` written again, and the zen4 table of model against machine run again.

## Where this stopped

- The Deck has not run `divide.py`, so its column above is the model's.
- The 2-by-1 reciprocal (A's 128-bit form) is not measured.
- B and C are sketched, not costed.
