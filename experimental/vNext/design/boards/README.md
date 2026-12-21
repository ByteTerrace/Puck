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
  The bishop's 45 KB fits, and `pext` wins. Zen 4 has 1 MB of L2, so the Steam Machine may judge the rook differently.
- Kindergarten's rook at the low end is 56 instructions because the file's `extract` under a constant mask is lowered by halving steps.
  One multiplication gathers those six bits in order with no two partial products meeting (multiplier bits 15, 22, 29, 36, 43 and 50); a
  fourth lowering form for constant masks, chosen where such a multiplier exists, would make it three operations.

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
