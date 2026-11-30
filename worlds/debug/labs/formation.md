# The assignment lab

[formation.puck](formation.puck) exercises `solveFinite`'s weighted assignment model
([reference](../../../docs/reference/state/transforms.md#find-or-check-a-minimum-cost-assignment)):
every source takes one distinct target, the total of their costs is the least
possible, and when one target closes the last answer is repaired in place
instead of solved again. The game around it is a field commander's. Six squads
(the sources) take six of eight positions (the targets), and a squad's cost for a
position is its walk there, plus what poor cover costs a squad of its size, plus
a penalty when the squad is too big for the position. The cost matrix is a
`map` over two small tables in the document, so editing a squad or a position
changes the whole matrix.

The lab boots on the stage like the others. The gallery's lab wing reaches it
through its door `lab-formation`, and the `arrival` frame behind the seat leads
back there.

## Reading it

`world.state formationReport` prints one line:

```text
SOLVED P0 A5 S6 G7 M1 H2 w188 c000 k000 o11111111 s11111111
```

- The status word, then each squad's initial and its position: Pikes, Archers,
  Scouts, Guards, Medics, Herders. Positions are 0 ford, 1 orchard, 2 mill,
  3 field, 4 ridge, 5 tower, 6 bridge, 7 barn.
- `w` is the counted solver work of the last repair or solve, `c` the work of the
  last cold comparison. Work is a count of edges, vertices settled and label
  updates, not time. A solve that finds its saved certificate still current does
  nothing and reads `w000`.
- `k` is the least total cost of the standing answer, which the solve's `optimum`
  slot records (`world.state formationCost`; the cold comparison's is
  `formationColdCost`). The repaired and the cold answer always agree on it,
  whichever equally good positions they pick.
- `o` is the open positions (digit 0 is the ford), `s` the positions the standing
  answer was solved for. They differ while a request is refused.

`world.state formationManualText` and `world.state formationTwinReport` read the
other two outputs; the twins' report ends with `a`, 1 when another placement
reaches the same cost and 0 when the standing one is the only one.
`help formation` lists every verb with its usage.

Some squads are restricted: the archers may stand only on the tower and the
barn, the guards not on the ridge or the tower, the medics not on the field.

## Scenarios

| Try | Verb | What to look for |
|---|---|---|
| The first answer | none, it boots solved | `P0 A5 S6 G7 M1 H2`, work 188. |
| Repair | `formation.close 0` | Only the squad on the ford moves: `P6 A5 S4 G7 M1 H2`, `w065`. |
| Repair against cold | `formation.cold` | `c222` for the same open positions, so the repair did under a third of a fresh solve's work. The cold answer lands in separate rows and may place squads differently at the same cost. |
| A broad change | `formation.open 0` | Opening is not a withdrawal, so it solves from scratch: back to `P0 A5 S6 G7 M1 H2`, `w188`. |
| Eligibility at work | `formation.close 5` | The archers were on the tower, may use only the barn, and move there: `A7`. |
| Infeasible, refused | `formation.siege` | The tower and the barn close. Six positions are still open for six squads, yet the archers have none. The status reads `REFUSED NO LEGAL ASSIGNMENT`, the layout is the previous one, and `s` differs from `o`. `formation.open 5` or `formation.reset` recovers. |
| Unknown is not infeasible | `formation.starve` | A from-scratch solve with a budget of one. The status reads `UNKNOWN ... NOT PROVEN INFEASIBLE` and the layout is unchanged. |
| A manual check | `formation.check 0 5 2 3 4 1` | `world.state formationManualText` reads `LEGAL`: distinct, open and permitted, though not cheapest. |
| Not permitted | `formation.check 0 1 2 3 4 5` | `ILLEGAL`: the archers may not stand on the orchard. |
| Not distinct, or closed | `formation.check 0 5 2 3 5 1`, or `formation.close 4` then the first check | `ILLEGAL`: the tower is taken twice; the ridge is closed. |
| Ties | `formation.twins`, `formation.twins.close 0`, `formation.twins.cold` | Three identical twins, four positions, every cost zero. `w012`, then the warm repair gives `w312` (one twin moved), and the cold solve of the same mask gives `c123`. Equal cost does not mean equal placement. |
| Another equally good placement | `formation.twins`, then `formation.twins.variant 1` through `8` | The report ends `a1`: other placements reach the same cost. Each number turns the solver's own answer that many times along tight cycles and paths: `w312`, `w302`, `w301`, `w201`, `w231`, `w230`, `w130`, `w120`, all at cost zero. `formation.twins.variant 0` is `w012` again. The turns are a fixed sequence, not a ranking, and need no fresh solve. |
| Not enough positions | `formation.twins.close 1` after that | The twins' status reads `REFUSED FEWER OPEN POSITIONS THAN TWINS` and the answer stands. `formation.twins` resets. |

`formation.close <n>`, `formation.open <n>` and `formation.reset` are the
general controls: close or open any of the eight positions, or open all and
solve. The report rebuilds a tick after each.

## What the lab shows an author

- One cost matrix and one eligibility mask per squad drive three uses of the
  same model: optimize, repair and check.
- A refused firing rewinds whole, so a solve that names a `refusal` slot records
  its verdict there instead (`formationVerdict`: 0 answered, 1 no legal
  assignment, 2 work budget exhausted, and for a manual check 0 legal or 1
  illegal) and the firing carries on: one rule branches on the verdict to set the
  status and the masks, with no second rule behind the same gate. The answer rows
  keep their previous values unless the solve answered.
- The saved matching and its labels live in a `ruleOwned` text row. The solver
  checks it against the declared model before reuse, so a console edit cannot
  forge it.

The rules are checked headlessly by `ConstraintLabTests` in
`tests/Puck.World.Transpiler.Tests`, which drives the same rows these verbs write.
