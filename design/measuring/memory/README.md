# Copies that pass the caches by, and prefetches

Neither is built. No code of the library or of a node, and no world here, has enough data for it. The numbers are from
one core of a Steam Deck (Zen 2, 32 KiB, 512 KiB and 4 MiB of cache), with nothing else running.

## Copies and fills

Counts of the clock (2.69 GHz) for a byte: the copy alone, then with a reader that takes all of it right after. `plain`
is what [Views.copy](../../../src/std/memory/views.puck) does, with vectors of 32 bytes. `past` writes with `vmovntdq`.
Before a cold one neither side is in a cache.

| Copy | plain, warm | past, warm | plain, cold | past, cold |
|---|---|---|---|---|
| 64 KiB | 0.078 / 0.119 | 0.106 / 0.312 | 0.325 / 0.355 | 0.184 / 0.354 |
| 1 MiB | 0.077 / 0.105 | 0.109 / 0.273 | 0.312 / 0.364 | 0.180 / 0.340 |
| 4 MiB | 0.358 / 0.482 | 0.142 / 0.339 | 0.326 / 0.500 | 0.195 / 0.345 |
| 16 MiB | 0.353 / 0.512 | 0.203 / 0.371 | 0.348 / 0.507 | 0.202 / 0.361 |

| Fill | plain, warm | past, warm | plain, cold | past, cold |
|---|---|---|---|---|
| 64 KiB | 0.027 / 0.055 | 0.103 / 0.275 | 0.181 / 0.206 | 0.103 / 0.270 |
| 1 MiB | 0.050 / 0.073 | 0.109 / 0.270 | 0.168 / 0.218 | 0.109 / 0.269 |
| 4 MiB | 0.103 / 0.202 | 0.109 / 0.267 | 0.185 / 0.288 | 0.109 / 0.268 |
| 16 MiB | 0.219 / 0.367 | 0.110 / 0.270 | 0.205 / 0.365 | 0.110 / 0.267 |

- Reader included, writing past the caches takes a quarter to a third less for copies from 4 MiB and fills from 16 MiB on.
  Below that it costs two to five times as much where the data was warm. Where it was cold, a copy comes out even and a
  fill loses.
- That size is 4 MiB here, and other processors have more, so one constant would be wrong on some of them.
- `rep movsb` and `rep stosb` win nowhere by more than 7 %, except by 14 % for a warm copy of 4 MiB with its reader, and
  take up to 3.3 times as long from 256 KiB on. `clzero` fills as `vmovntdq` does, and a copy that clears each line first takes
  14 to 16 counts a byte.

### In a node

- Each tick copies the state that passes show into two halves of a slot
  ([Plans.copies](../../../src/node/plans.puck)). In nightshift the whole tick, with these copies, misses the
  second cache about 30 times in 49 us.
- A world made for this, with 4 MiB of state and one pass that shows all of it, takes 1.36 to 1.39 ms for an instant, and
  0.28 ms if the pass shows one number. So the two copies take 1.1 ms, as the table says (2 × 4 MiB × 0.358). Written past
  the caches they would take 0.45 to 0.65 by the table.
- If a world comes to show that much, first copy only the pages that changed since the slot was last written. The
  hash of the state already knows the pages of a tick, and 64 of 1,024 changed in that world.
- Copies of a whole arena happen once, when a plan changes or a save is read. Saves copy pages of 4 KiB.

## Prefetches

A loop reads a number from a list, and 16 bytes from that line of a table, and then works on them. It asks for the lines
of the entries 4 to 32 ahead, and the best of these distances counts. Its time beside that without a prefetch, for three
amounts of work:

| Table | 1 to 12 ns | 14 to 115 ns | 80 to 194 ns |
|---|---|---|---|
| 32 KiB | 1.06 | 1.00 | 0.97 |
| 256 KiB | 0.88 | 0.92 | 0.98 |
| 1 MiB | 0.64 | 0.71 | 0.91 |
| 4 MiB | 0.47 | 0.46 | 0.75 |
| 16 MiB | 0.34 | 0.15 | 0.48 |

So a prefetch needs a table of 1 MiB or more, and a caller that knows its next places. [gridclock.puck](gridclock.puck)
tells what the library could win at most, by the same work on data that already lies in the order in which it is read:

| | Scattered | In order |
|---|---|---|
| `BroadPhase.build`, 65,536 spheres | 36 ns a sphere | 22 |
| `BroadPhase.build`, 1,048,576 spheres | 265 | 23 |
| `BroadPhase.pairs`, 65,536 spheres | 1,550 ns a sphere | 1,520 |
| `BroadPhase.pairs`, 262,144 spheres | 2,390 | 2,220 |
| `BroadPhase.pairs`, 1,048,576 spheres | 5,850 | 5,800 |
| `Indexes.find`, 8,192 slots | 9.2 ns | 7.4 |
| `Indexes.find`, 262,144 slots | 14.7 | 10.0 |
| `Indexes.find`, 1,048,576 slots | 54 | 10.0 |

- `pairs` and `build` together win at most 10 %, with 262,144 spheres, and about 3 % below that. In order the keys are sorted
  from the start too, so the true share is smaller.
- `Indexes` and `Maps` take one key at a time, so there is no next place to ask for. A form for many keys would pay from
  about a million slots on. In a link of the compiler, which uses them most, look-ups in them are about 1 % of what
  misses the second cache.
- `SpatialGrid` takes at most 4,096 points, so its data stays far below 1 MiB.

To link it and run it:

```sh
stubs=$(ls src/stub/{gates,faults}.puck)
puckc link design/measuring/memory src/puckc/shell.puck src/std $stubs src/stub/linux --platform linux --out out/measuring/gridclock
out/measuring/gridclock
```
