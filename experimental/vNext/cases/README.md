# Programs that use the parts together

`front/cases` checks each file here and runs its examples. Each is written the way an author of a concept world would,
and what the language refused on the way stands below with its smallest form.

| File | What it is | Parts |
|---|---|---|
| `squad.puck` | soldiers that look for the nearest enemy, march and strike | populations, behaviour |
| `lift.puck` | two lifts, a queue of calls, riders who may leave | two populations that name each other, behaviour, facts |
| `shots.puck` | shots that know who fired them | names of the fallen, behaviour |
| `army.puck` | sides with units of their own, each with a queue of orders and a trail | a population in a struct, members that hold arrays, behaviour, `Queues` |
| `camps.puck` | camps with queues, units and a map, put back in one line | structs open in a type, start values in place |
| `rounds.puck` | a fight in rounds, started over whole by one of its own scripts | `state = State()`, scripts that stop themselves so, names that lead to nobody |
| `four.puck` | four in a row against an opponent that looks four moves ahead | functions that call themselves, `property` against a plain search |
| `moved.puck` | a write whose right side changes the index that it goes to | behaviour, facts about places |
| `words.puck` | the words of a language and what each is, looked up in a table | texts in a table, the lookup of a text |
| `given.puck` | constants worked out from a table and a block, and a missing answer beside a value | constants, behaviour, optional values |
| `shore.puck` | a harbor that asks how many boats, how much cargo, whether any, whether all, the least and the most | queries over populations and ranges |

## Refused, though right

| Smallest form | What it says | Whose |
|---|---|---|
| `if a == b { return 0 } return if a < b then a + 1 else a - 1` with `a: u32 in 0..4, b: u32 in 0..4` | `R001`: `a - 1` can be negative. The two tests together say `a > b` | facts |
| `where n <= 70, result <= n` | `S001`: expected `{`. Write `and`; the message could say so | facts |
| `var goal = s.at` with `at: fixed64x2 in -64..=64`, then `s.at = goal` | `R015`: `var` forgets the range, `let` keeps it | ranges |
| `each(own = &state, do = (i) { ... })` with a block that touches no field | `T036`: a call cannot take both. With `of = flock` it can | behaviour |

## Missing

- A population in a member of another, such as the crew of each ship in `ships: [Ship; ..=20]`, in a struct with a type left
  open, and as a local. One in a struct has no members with scripts. `property(camp: &Camp)` draws no camp with an army.
- `property(of: flock)` draws at most 39 places, so nothing that hangs on the 64 of a word is found by it.
- A function that only reads its module's state cannot say so: there is `own: &State` and no `own: State`. So each call
  through an input counts as one that may remove members there: `for u in force.units { force.strength() u.hp }` is `E014`
  if a unit holds arrays.
- Members by owner and kind without a look at all of them. `count(of = soldiers, which = (s) { s.side == side })` costs
  what all the living cost, each time.
- All decide on one state, then it is applied: written as two loops here. Nothing says that the first writes only what
  it decides.
- `if let` and `match` as an expression: `let goal = if let t = flock[id] then t.at else here`.
- An array with an element for each variant: `fallen[u8(s.side)]` needs a numbered enum.
- In a pass, `shown(flock.count)` and `shown(flock[shown(leader)])`.
- The name that a receiver gave, back in the answer of a question.
- What a population costs beside its loops follows the room for it, not the living: the hash of the state after each
  tick, and the copy for the screen if a pass shows it.
- `Meadow` asks with one question for each place. If its sheep could die while a question waits, the answer would meet
  who came after: the name has to be kept beside the question.
