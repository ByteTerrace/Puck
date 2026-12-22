# Runtime and wide divisors

**This page ends when** range-derived division widths and the Zen 2 divider fit land in `bootstrap/Compiler/X64/`, and load-time divisor reciprocals (`Integers.divisor` or loop hoisting) and 128-bit divisibility tests are either landed or rejected by measurement.

## 1. 128-bit divisibility (`x % c == 0`)

The rules `x - x / a * a == 0` of `src/compiler/rules.puck` rewrite constant-divisor divisibility checks through a modular inverse up to 64 bits. 128-bit remainders still use the quotient path. A mod-`2^128` inverse multiply costs three multiplies; whether it beats the quotient remainder on Zen 2 and Zen 4 is unmeasured. Measurement on both targets decides whether to widen these rules.

## 2. Load-time and loop-invariant divisors

Modules still divide by runtime values fixed across ticks: `Rates.share` (`total / i128(hz)`), `Springs.ticked` (`radians / i64(hz)`), and `PresentSlots.publish` (by stride). No module in `src/std/` or `worlds/` currently has a counted loop dividing by a loop-invariant non-constant integer.

Cycles per division (chain / flood) from [`zen4/divide.py`](zen4/divide.py) and [`zen4/divide.txt`](zen4/divide.txt) at commit `ae17d7e006`, 20 quiet rounds each on Steam Machine (Zen 4) and Steam Deck (Zen 2, processor 3):

| `u64` operation | Zen 4 | Steam Deck (Zen 2) |
|---|---:|---:|
| `div r64` by 10 (64-bit quotient) | 16 / 10.2 | 44 / 44 |
| `div r64` by `2^61 + 1` (2-bit quotient) | 10 / 7.6 | 15 / 15 |
| multiply by `m`, shift (by 10) | 6 / 4.3 | 6 / 5.2 |
| multiply by `m`, add fixup (by 7) | 9 / 8.0 | 9 / 9.0 |
| 128/64 `div`, 64-bit quotient (`Rates.share`: `i128` by `hz`) | 18 / 13.0 | 45 / 45 |
| 128/64 `div` for reciprocal `2^(64+s) / d` | 14 / 8.3 | 26 / 26 |

Cycles per call for a loop of `N` divisions by one divisor below `2^16`, from [`zen4/invariant.py`](zen4/invariant.py) and [`zen4/invariant-zen4.txt`](zen4/invariant-zen4.txt) on the same machines and commit (`P`: `div` in loop; `C`: branch-free reciprocal computed at loop entry; `A`: reciprocal computed beforehand and loaded at entry):

| `N` | Zen 4 `P` | Zen 4 `C` | Zen 4 `A` | Steam Deck `P` | Steam Deck `C` | Steam Deck `A` |
|---:|---:|---:|---:|---:|---:|---:|
| 1 | 7.97 | 12.15 | 3.35 | 37.8 | 46.0 | 3.8 |
| 2 | 15.91 | 13.58 | 5.56 | 75.6 | 46.3 | 6.7 |
| 4 | 31.80 | 21.41 | 10.23 | 151.2 | 46.3 | 13.0 |
| 8 | — | — | — | 302.3 | 70.3 | 25.9 |
| 16 | 127.18 | 67.98 | 40.17 | 604.5 | 97.6 | 51.1 |
| 64 | 508.61 | 179.98 | 166.72 | — | — | — |

At `N = 64`, Steam Deck rejected the sample as noisy because 12 copies crossed a kernel tick. `C` pays one 128/64 `div` at entry and wins from `N >= 2`; `A` wins at every `N`.

Three proposals remain open:

- **2C (compiler loop hoisting):** Build the reciprocal before a counted loop that divides at least twice per entry by a loop-invariant divisor. Waits for a real loop in `src/std/` or `worlds/`.
- **2A (`Integers.Divisor` value):** Add `Divisor { d: u64 in 1.., m: u64, shift: u8, add: bool }`, `Integers.divisor`, `Integers.divide`, and `Integers.modulo`, plus a Möller–Granlund 2-by-1 128-bit form for `Rates.share` (unmeasured). Lands when a world profile justifies storing a reciprocal across ticks.
- **2B (built-in `x / per`):** Language support for dividing directly by a `Divisor` so the checker preserves bounds. Waits until 2A has callers.

Vector lane division (`vpmuludq` on `u32`, IFMA on `u64` below `2^52`) is unmeasured future work.

## 3. Division timing model

`Products/Usual.cs` already records `workload`-block mean quotient bits, and `X64/Zen4.cs` already uses `9 + bits / 8`. Three changes remain open:

1. Derive static quotient-width upper bounds from `Quotients.Bound` (`bits(max |x|) - bits(min |d|) + 1`) for longest mode and as a cap on usual mode, replacing the fallbacks `Assembler.HalfQuotient` (5), `WholeQuotient` (10), `LongQuotient` (32), and full operand width.
2. Update `Zen2.Core.Divide` from `(12, 2, 2)` to the measured Steam Deck fit `13.5 + bits / 2`.
3. Assign separate widths to 8- and 16-bit divisions and `isqrt`'s Newton step.

Decided by running `prices/board` and `prices/measured` after the change.
