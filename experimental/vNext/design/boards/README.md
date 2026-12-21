# Sliding attacks, form by form, at both ends

`Boards` (src/std/boards.puck) holds the squares a rook or bishop attacks on an 8×8 board in two forms, and `Extracted` (extracted.puck,
here) a third, for timing. Each is held to a walk along each ray by `every`, and eight planted faults are refused by them:

- **extracted** (design only): the occupancy under the square's mask, extracted, indexes a table of every occupancy (rooks 102,400
  entries, bishops 5,248 and 448 of padding that lets the index be proved). At the upper end `extract` is one `pext`; at the low end a
  loop over the mask's set bits (Lower/Deposits.cs).
- **kindergarten**: each line's six inner squares index a table of 8 × 64. The rook's rank is a shift and a mask, and its file an `extract`
  under a constant mask once the occupancy is shifted to file a. Each diagonal is gathered into a byte of files by one multiplication, the
  same at both ends.
- **filled**: Kogge-Stone fills over all sliders at once, three doubling steps a direction, as the gallery's boardSlide does
  (src/Puck.State.Topology/BoardQueries.cs, `SlideMask`).

The probe (`probe.puck`) draws a square and an occupancy of about a quarter of the board each round, and feeds the attacks into the next draw,
so a round waits for the one before. A stopwatch, the best of 7 runs of 200,000 rounds, three turns: a first look, not a verdict.

```text
dotnet build bootstrap/Laws -c Release
dotnet run --project design/boards/quick -c Release -- . design/boards/probe.puck
```

Run from `experimental/vNext`.

## The model, `puckc ask Boards.f --code [--upper]`

| form | low end (Zen 2) | upper end (Zen 4) |
|---|---|---|
| rook_extracted | 35 instructions, 78.3 ns (the loop) | 10 instructions, 3.3 ns |
| rook_kindergarten | 56 instructions, 6.0 ns | 26 instructions, 2.9 ns |
| bishop_kindergarten | 35 instructions, 7.4 ns | 35 instructions, 5.8 ns |
| rook_filled | 90 instructions, 8.0 ns | 90 instructions, 6.3 ns |
| bishop_filled | 102 instructions, 8.9 ns | 102 instructions, 6.3 ns |

## The i5-8400 (Coffee Lake: `pext` in one µop, 256 KB of L2)

| ns a round | low end | upper end |
|---|---:|---:|
| rooks_extracted | 23.44 | 9.12 |
| rooks_kindergarten | 5.01 | 3.50 |
| rooks_filled | 6.13 | 6.13 |
| bishops_extracted | 12.54 | 3.37 |
| bishops_kindergarten | 5.81 | 5.88 |
| bishops_filled | 6.40 | 6.41 |

- At the low end the extracted forms take the loop, and lose to every other form, as the Deck's numbers say they must.
- At the upper end the rook's table of 800 KB does not fit the L2 of 256 KB: a drawn square and occupancy miss it, and kindergarten wins.
  The bishop's 45 KB fits, and `pext` wins. Zen 4's 1 MB of L2 holds the rook's table (below).
- Kindergarten's rook at the low end was 49 instructions (56 at first) while the file's `extract` under a constant mask took halving steps. One
  multiplication gathers those six bits in order with no two partial products meeting (multiplier bits 15, 22, 29, 36, 43 and 50), and
  with that form (desktop-2060-extract) it is 29 instructions, 4.9 ns in the model: on the i5-8400 4.03 ns a round (was 4.88), eight
  pieces 14.74 (was 24.45). The upper end keeps `pext`.

## Eight pieces a round, on the i5-8400

Move generation looks up each of a side's sliders on its own, so their loads may overlap where the probe above waits for each one. The
`8` forms of the probe draw one occupancy and eight squares a round and look up all eight; the filled forms fill all eight at once. Rounds
still wait for each other.

| ns a round (eight pieces) | low end | upper end |
|---|---:|---:|
| rooks8_extracted | 137.27 | 17.95 |
| rooks8_kindergarten | 24.45 | 13.42 |
| rooks8_filled | 6.04 | 6.03 |
| bishops8_extracted | 78.19 | 7.74 |
| bishops8_kindergarten | 21.75 | 21.92 |
| bishops8_filled | 6.33 | 6.27 |

- Overlapped, the rook's table costs 2.2 ns a piece at the upper end against 8.75 for one waited for: the misses overlap. Kindergarten
  still wins the rook here (1.7 a piece), since Coffee Lake's L2 cannot hold the table and each miss goes to L3.
- The bishop's `pext` holds its lead (1.0 a piece against 2.7).
- The filled forms give the squares that any of the eight attacks, not each piece's own, so they suit a side's attacked squares (check,
  safety), not a move list; for that use they take 6 ns for all eight, the least of all.

## On the Steam Machine (Zen 4, 1 MB of L2)

`32dfed51c6`, the upper end, ns a round, one lookup waited for:

| form | rook | bishop |
|---|---:|---:|
| kindergarten | 3.40 | 5.96 |
| extracted (`pext`) | 6.94 to 7.69 | 3.78 |
| filled | 6.76 | 6.51 |

The verdict is the i5-8400's, kindergarten for the rook (2×) and `pext` for the bishop (1.6×), but the cause differs. The rook's 800 KB
table fits the 1 MB L2, but misses L1 every round and hits L2, about 14 cycles on the chain, and 0.33 L1 TLB misses a round come from its
200 pages of 4 KB. On 2 MB pages `pext` took the rook from 37.1 to 30.8 cycles, still behind kindergarten's 21.4. The probe waits for each
lookup, so latency decides; the eight-piece probe above asks whether overlapped lookups turn the rook to `pext` on Zen 4.

Eight pieces a round (`d2f3847797`, one core, two runs; the upper end also on 2 MB pages):

| ns a round (eight pieces) | low end | upper end | upper, 2 MB pages |
|---|---:|---:|---:|
| rooks8_extracted | 130.8 to 133.6 | 11.82 to 12.31 | 11.61 to 12.03 |
| rooks8_kindergarten | 24.73 | 13.76 | 13.75 |
| rooks8_filled | 6.14 | 6.13 | 6.14 |
| bishops8_extracted | 75.04 to 75.45 | 5.84 to 5.86 | 5.88 to 5.95 |
| bishops8_kindergarten | 25.14 to 25.20 | 25.04 to 25.20 | 24.95 to 25.11 |
| bishops8_filled | 6.61 | 6.61 | 6.61 |

Overlapped, the table turns the rook to `pext` on Zen 4 (1.5 ns a piece, against 7.0 waited for), about 13% ahead of kindergarten, where
the i5-8400's L2 keeps kindergarten ahead; 2 MB pages change nothing beyond noise. Filling all eight at once is twice as fast as either. The
bishop stays `pext`, 12% ahead of filled, where the i5-8400 has filled ahead. So on Zen 4: the rook filled for many sliders and
kindergarten for one, the bishop `pext` either way.

## The magic form

Magic multiplication needs a table in the order its multiplication hashes occupancies to. A comprehension fills a table one index at a
time, so each index would have to find an occupancy that hashes to it: for the rook's squares that is about 200 million trials at compile
time, against 107,648 entries now. The kindergarten rook's multiplications are the magic that gathers bits in order. A fancy magic table
waits for a constant that a function fills by writing to it, as a sort or a scatter would.

## On the Deck and the Steam Machine

```text
git fetch origin desktop-2060-boards
git switch --detach origin/desktop-2060-boards
cd experimental/vNext
dotnet build bootstrap/Laws -c Release
dotnet run --project design/boards/quick -c Release -- . design/boards/probe.puck
```

## Why extraction stays out of std

Built as constants, the extraction tables are rebuilt in every compile of std. With them in std the fast set ran out of memory
(node/save-life) and 13 laws ran past their limits. Std's `Boards` checks in under a second; `Extracted` takes 17 s.
