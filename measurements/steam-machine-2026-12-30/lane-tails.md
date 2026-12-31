# The end of a loop in lanes, before and after the mend

Steam Machine, Zen 4, thread 4, machine idle, 2026-12-30. Before: da3928ae63. After: 91762fba35, which has the mend 768b2b9755.

`tail.puck`, the sum of so many words, ns a call, least / median / greatest of 7 runs in turns, `--isa upper`:

| Words, page behind | before | after |
|---|---|---|
| 2048, untouched | 75.8 / 75.9 / 131.1 (3 of 7 above 131) | 76.5 / 76.6 / 76.7 (none) |
| 2048, touched | 75.8 / 75.9 / 76.1 | 76.6 / 76.7 / 76.7 |
| 2047, untouched | 75.8 / 75.8 / 76.9 | 75.9 / 76.0 / 77.0 |
| 2047, touched | 75.9 / 76.3 / 77.0 | 74.4 / 75.8 / 76.5 |

At 2047 words the last block still lies inside of the touched page, since the list begins on a line. So no row has a partial block that
reaches into an untouched page. Without `--isa upper` the program is that for Zen 2: 112 to 114 ns for all, before as after.

`puckc measure sums.puck`, cycles a call without the empty loop, median of seeds 1 to 7:

| Words | before | after | |
|---|---|---|---|
| 8 | 11.66 | 7.79 | -33 % |
| 9 | 11.33 | 12.21 | +8 %, 0.9 cycles; the ranges overlap |
| 64 | 24.20 | 21.15 | -13 % |
| 65 | 24.31 | 24.35 | the same |
| 2047 | 653.3 | 648.3 | within the spread |
| 2048 | 651.8 | 647.9 | within the spread |

By the listing of `Sums.total` (upper) the mend adds `and rsi,7` and `je` behind the whole blocks, over the mask and the masked load.

The raw rows are in [lane-tails](lane-tails). A shell loop drove the turns.
