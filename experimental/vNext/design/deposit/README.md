# Deposit and extract, by the instruction and without it

Times `Zorder.key2`, made for the low end (its constant mask lowered to the carry-less square that `Bits.spread2` has always been) and for
the upper end (`pdep`), and `deposit` and `extract` under masks the compiler cannot see, by `pdep` and `pext` and by a loop over the mask's
set bits without a branch. Each round's result feeds the next draw, so a round waits for the one before; the draw alone is taken away.

```text
dotnet build bootstrap/Laws -c Release
dotnet run --project design/deposit/quick -c Release -- . design/deposit/probe.puck
```

Run from `experimental/vNext`. The quick runner links against the laws' build, so in a fresh tree build the laws first, as the first line
does. A stopwatch, the best of 7 runs of 200,000 rounds, three turns: a first look, not a verdict.

On the i5-8400 (Coffee Lake, `pdep` and `pext` in one µop, latency 3):

| | low end | upper end |
|---|---:|---:|
| `Zorder.key2`, ns a key | 3.10 | 0.53 |

| mask (set bits) | `pdep` | `pext` | deposit loop | extract loop |
|---|---:|---:|---:|---:|
| `8000000000000001` (2) | 0.77 | 0.77 | 1.94 | 1.86 |
| `0101010101010101` (8) | 0.77 | 0.77 | 7.17 | 6.95 |
| `000101010101017E` (12) | 0.77 | 0.77 | 11.06 | 11.10 |
| `00FF00FF00FF00FF` (32) | 0.77 | 0.78 | 29.91 | 32.53 |
| `5555555555555555` (32) | 0.77 | 0.77 | 30.45 | 32.52 |
| `FFFFFFFFFFFF0000` (48) | 0.77 | 0.77 | 45.92 | 49.79 |

uops.info gives Zen 2 `pdep` and `pext` as microcode: 6 and 7 µops, 18 cycles from the mask, one each 19 cycles; Zen 3 and 4 as one µop,
latency 3.

On Zen 4 (the Steam Machine, AMD Custom CPU 1772, family 25 model 124), at 496739d761:

| | low end | upper end |
|---|---:|---:|
| `Zorder.key2`, ns a key | 2.61 | 0.76 |

`pdep` and `pext` add 0.62 at every mask. The deposit loop takes 1.49, 5.50, 8.90, 25.21, 25.26 and 38.87, and the extract loop 1.03,
4.78, 7.86, 28.25, 28.18 and 44.49, at 2, 8, 12, 32, 32 and 48 set bits.

The Deck's run says whether a variable mask should keep `pdep` there, and below how many set bits the loop wins.

On the Deck (Zen 2, two runs within 0.1 ns): `Zorder.key2` takes 3.62 ns at the low end and 77.89 at the upper end, 21 times slower.
`pdep` grows with set bits, about 3 ns plus 1.1 ns a bit, so about 19 cycles at 2 bits and 208 at 48; uops.info's 18 cycles holds only
for few bits. `pext` grows the same way and depends on the pattern at 32 bits (`00FF…` 37.9, `5555…` 47.2). The loop wins at every
count: deposit 2.07, 8.02, 12.17, 33.04, 33.08 and 49.45 against `pdep` 5.45, 9.76, 13.61, 38.24, 38.23 and 59.54; the extract loop wins
up to 32 bits and is level at 48.

## Where this stands

Branch desktop-2060-deposit, merged with the tip's explicit arms, the Core seam and Zen 4.

Built:
- the PIR instruction (`bits.deposit`, `bits.extract`), the builtins `deposit` and `extract`, and `Int.Deposit` and `Int.Extract`;
- `Tier` (Low, Upper) through `Linker.Compile` and `Native.Load`, with `pdep` and `pext` in the emitter at the upper end alone;
- `Lower/Deposits.cs` for the low end. A constant mask lowers to the carry-less square, runs, or halving steps. Any other mask lowers to
  `probe.puck`'s loop over its set bits, which the Deck's numbers above show beats `pdep` and `pext` at every count;
- prices by set bits. `Core.Scatter` prices `pdep` and `pext`: on Zen 2, 11 cycles and 4 more a set bit of the mask (at the longest all of
  them); on Zen 4, 3 cycles whatever the mask. The emitter hints a constant mask's set bits, or half the width, in `Hints.Widths`, beside
  a division's usual quotient;
- Values keeping the value number through a lossless wrap, so `Bits.spread2` as a deposit keeps its bytes;
- the laws:
  - x86/deposits: constant masks lowered, the loop at the low end and `pdep` and `pext` at the upper, as PIR and as code;
  - x86/members: the upper end emits `Code.Deposit` and `Code.Extract`;
  - x86/model: the rows on both cores, longest and by set bits;
  - x86/forms, x86/declared, x86/cores and x86/printed.

Open, in order:

1. **The binding, sealed once in the stub**, is not built. The node resolves a priority-ordered list (first available and profitable) to an
   active mask, the stub seals it at `host.map` and `fill_slots`, and the node logs it. Roots (`Zorder.key2` first) are named by hand and
   compiled once a tier. Until the Surface's judge proves `deposit` and `extract`, simulation binds the low tier alone.
2. `puckc ask ... --code --upper`, compiling with `Tier.Upper` and pricing on `Zen4.Core`.
3. Then the queue in design/code/README.md: bitboards (magic on Zen 2, PEXT on Zen 4), ternlog with bit-sliced Life, records per feature
   class.
