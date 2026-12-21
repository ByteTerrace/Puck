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
