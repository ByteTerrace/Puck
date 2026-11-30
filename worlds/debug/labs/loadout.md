# The knapsack lab

[loadout.puck](loadout.puck) exercises `solveFinite`'s multiple-choice knapsack
([reference](../../../docs/reference/state/transforms.md#choose-one-item-per-group-under-a-shared-capacity)):
exactly one item comes from each group, their weights must fit one shared
capacity, and the total value is the greatest possible. Ties go to the lowest
item numbers. The game around it is a traveller's kit with four gear groups.

The lab boots on the stage like the others. The gallery's lab wing reaches it
through its door `lab-loadout`, and the `arrival` frame behind the seat leads
back there.

## The kit

Item 0 of a group is going without. Weights and values are the document's two
parallel tables.

| Group | Items (weight, value) |
|---|---|
| Weapon (`W`) | 1 sword (4, 7), 2 bow (3, 6), 3 staff (6, 10) |
| Armour (`A`) | 1 leather (3, 5), 2 chain (6, 9), 3 plate (9, 12) |
| Pack (`P`), required | 1 satchel (2, 3), 2 haversack (5, 7), 3 cart (8, 9) |
| Charm (`C`) | 1 lantern (0, 2), 2 cursed ring (0, -3), 3 amulet (1, 4), 4 twin amulet (1, 4) |

The pack's item 0 is not permitted, so every legal choice carries a pack. The
lantern weighs nothing, the cursed ring weighs nothing and costs value, and the
twin amulet is the amulet again.

## Reading it

`world.state loadoutReport` prints one line:

```text
SOLVED W2 A1 P2 C3 w012/012 v022 t06
```

The status word, the item picked in each group, `w` the total weight over the
capacity, `v` the total value (the solve's `optimum`) and `t` how many different
kits reach it (the solve's `ties`). `world.state loadoutManualText` reads the last
manual check. `help loadout` lists the verbs.

## Scenarios

| Try | Verb | What to look for |
|---|---|---|
| The first answer | none, capacity 12 | `W2 A1 P2 C3 w012/012 v022`. |
| Growing the capacity | `loadout.cap 6`, then 9, 16 and 24 | The picks change as room grows: `W2 A0 P1 C3` (13), `W2 A1 P1 C3` (18), `W1 A2 P2 C3` (27), `W3 A3 P3 C3` (35). Each change solves again on the next tick. |
| Zero-weight items | `loadout.cap 2` | Only the satchel fits, and the weightless lantern still adds value: `W0 A0 P1 C1 w002/002 v005`. The cursed ring is never chosen. |
| A required group with no fit | `loadout.cap 1` | The lightest pack weighs 2. The status reads `REFUSED NO LEGAL CHOICE` and the picks are the previous ones. `loadout.cap 2` recovers. |
| Ties | `loadout.cap 12` | The amulet and its twin are equal, and the lower item number, `C3`, wins at every capacity with room for one. `t` counts every kit that reaches the best value, not only that pair. |
| Another equally good kit | `loadout.variant 1`, then 2 | Each number reads back the next of the tied kits in item order, at the same `v`, wrapping round after the last (`loadout.variant 0` is the first again). A rule can feed it a seeded draw to pick a kit at random among the best. |
| A table the budget cannot fill | `loadout.cap 300` | Filling the table and reading the choice back costs more than the lab's budget of 4096, so the refusal is `UNKNOWN WORK BUDGET EXHAUSTED, NOT PROVEN INFEASIBLE`. Capacity 254 is the largest the budget covers. |
| A starved budget | `loadout.starve` | The same refusal for a budget of one, before any table is filled; the picks stand. |
| A manual check | `loadout.check 1 1 1 2` | `LEGAL`: permitted items that fit (9 against 12), even though it takes the cursed ring. A check does not ask for the best. |
| Too heavy | `loadout.check 1 2 1 3` | `ILLEGAL`: 13 against the capacity of 12. |
| A forbidden item | `loadout.check 1 1 0 0` | `ILLEGAL`: the pack's item 0 is not permitted. |

## What the lab shows an author

- One pair of tables and a live `capacity` slot drive optimize and check, and
  the capacity is an ordinary slot any rule or console verb can change.
- The solver needs no saved certificate: it fills a small table each time, so a
  capacity change is a fresh exact answer, and work is `(capacity + 1)` times the
  number of eligible items.
- A refusal because the budget ran out is a different verdict from a refusal
  because nothing fits. The solve names a `refusal` slot, which records 0, 1 or 2
  and lets one rule branch on it instead of pairing each solve with a second rule
  behind the same gate.

`ConstraintLabTests` in `tests/Puck.World.Transpiler.Tests` compares every
capacity from 0 to 40 against complete enumeration.
