# The compatibility lab

[seating.puck](seating.puck) exercises `solveFinite`'s general model
([reference](../../../docs/reference/state/transforms.md#solve-finite-compatibility-constraints)):
each unknown takes one value from its domain, and pairwise tables say which
values two unknowns may take together. The solver narrows the domains by
propagation, then searches in a fixed order within a counted budget, and returns
the first assignment it finds. It does not optimize. The game around it is a
dinner's seating: six guests, three tables.

The lab boots on the stage like the others. The gallery's lab wing reaches it
through its door `lab-seating`, and the `arrival` frame behind the seat leads
back there.

## The rules of the table

Ada, Bram and Cato are mutually apart. Dara sits with Eli, and apart from Cato.
Eli is apart from Fen, and Fen sits with Ada. A guest's `pin` is a mask of the
tables they may take, and `seating.tables` closes tables for everyone.

## Reading it

`world.state seatingReport` prints one line:

```text
SOLVED A0 B1 C2 D1 E1 F0 t111 n06 e1
```

The status word, each guest's initial and table, `t` the open tables (digit 0
is table 0), `n` how many seatings the pins and tables allow, and `e` 1 when that
count is exact (0 when its own budget ran out first and it is a lower bound).
The solve counts after it answers, so a refused solve leaves the previous count. `help seating` lists the verbs. The solve names a `refusal` slot
(`world.state seatingVerdict`: 0 answered, 1 the search proved no seating exists,
2 the budget ran out), so one rule branches on the verdict instead of pairing
the solve with a second rule behind the same gate.

## Scenarios

| Try | Verb | What to look for |
|---|---|---|
| The first answer | none, it boots solved | `A0 B1 C2 D1 E1 F0`: guest order and table order decide, so the same inputs always give the same seating. `n06 e1`: six seatings are legal, and this is the first. |
| A pin | `seating.pin Ada 2` | Ada may take only table 1, and the rest follow: `A1 B0 C2 D0 E0 F1`, `n02`. |
| A contradiction | `seating.pin Fen 4` next | Fen is pinned to table 2 but sits with Ada at table 1. Propagation and search find nothing, so the status reads `REFUSED NO LEGAL SEATING` and the previous seating stands. `seating.pin Fen 7` lifts the pin and the status returns to `SOLVED`. |
| Proof by search | `seating.tables 3` | Only tables 0 and 1 are open, which cannot seat three mutual rivals. The solver searches the whole space within its budget, so the refusal is a proof. `seating.tables 7` recovers. |
| Unknown is not infeasible | `seating.starve` | The same problem with a budget of one: `UNKNOWN WORK BUDGET EXHAUSTED, NOT PROVEN INFEASIBLE`, the seating stands. |
| Several pins | `seating.pin Dara 4`, then `seating.unpin` and `seating.pin Eli 2` with `seating.pin Cato 1` | `A0 B2 C1 D2 E2 F0` (`n02`), then `A2 B1 C0 D1 E1 F2` (`n01`, the only seating left): the seating that the pins force, still by guest order. |

`seating.unpin` lifts every pin, opens every table and seats again.

## What the lab shows an author

- A pairwise table is a list of masks, one per value of the left unknown.
  "Apart" and "together" are the two shapes this lab writes, and the model
  accepts any.
- A live `from` mask per unknown, here derived each tick from a pin and the open
  tables, restricts a fixed domain without recompiling the plan.
- The answer is the first one found, not the best. A question about preference
  needs the assignment or knapsack model, not this one.

`ConstraintLabTests` in `tests/Puck.World.Transpiler.Tests` runs the same pins
and refusals headlessly.
