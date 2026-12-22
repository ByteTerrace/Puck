# Cases

A case is a program with what the check must say or do, run by `puckc check`. A new test of the language is a file here.
`puckc check --each cases` checks each file below as a program of its own, with the standard modules it imports, and
`front/cases` does the same. A program without `// says` must check, and its examples and properties must hold.

## What a case says

```puck
// edits mend it
module Bag
fn left(bag: u32, taken: u32) -> u32 {
  return bag - taken // says R001 placeholder "nonnegative"
}
```

- `// says R001` after code expects a diagnostic with that code that begins on that line. On a line of its own it speaks of
  the first line below that is not itself such a line, or of the end of the file. The check must say exactly what the case
  says: a code that is not said, or said and not given, fails the case.
- After the code may come how its edit is trusted: `fix` (`--fix` applies it), `suggestion`, `placeholder` or `no edit`.
  Then texts in double quotes that its problem, note or help holds. Commas separate what one line says.
- `// edits mend it` asks that the edits of all diagnostics, applied round after round, give a program that checks.
- Every headline that a case meets is one line without a final period ([messages](../spec/words.md)).
- `puckc check --say <path>` writes into each file what the check says of it now, keeping the texts in quotes. Read what it
  wrote before you keep it: it says what is, not what should be.

## Pages

The code blocks of a page are programs too: `--each` takes a `.md` file or a folder of them, and `front/cases` takes `spec`,
`design` and the README. A block that begins with `module`, after comments, is a whole program and is checked as a case
is. Another is a part of one: each of its paragraphs has to read as module items, as the members of a `state` or a
`world`, or as the statements of a function, where `...` stands for code left out. What is wrong is told at the line of the page.

## Where they are

| Folder | What its cases are |
|---|---|
| this one | programs written the way an author of a concept world would, which check and whose examples hold |
| `refused/` | a program that the checker refuses, named by the code that it is for, with how its edits are trusted and that they mend it |
| `shown/` | what a pass proves of numbers that it reads twice with `latest`, and what it refuses |
| `missing/` | **what the language lacks**: each file says in its first line what is missing and what the check says of it today. A case there fails the day the gap is mended; whoever mends it moves the file out of `missing/` and takes its `says` away. What no program can show stands on [design/missing.md](../design/missing.md) |

## The programs here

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
| `spellings.puck` | the spellings of instructions, a row for each | `positional struct` in tables, state, a shader and another module |
| `pinned.puck` | the hash of a file beside one that was pinned, of any length | `==` between an array and a view |
| `peeked.puck` | a reader that looks one byte ahead, and conditions with a name | what a `let` says of the condition that it was made under |
| `given.puck` | constants worked out from a table and a block, and a missing answer beside a value | constants, behaviour, optional values |
| `until.puck` | a cast of four pulses that a stagger ends at once, and one that its own time ends | `until` in scripts, with a condition and with a time |
| `hall.puck` | eight duels at a time, each in a world of its own that ends with its answer | `new` in a port, an exported script |
| `ports.puck` | a harbor whose boats are loaded, weighed and turned, each call after the value that it is about | `x.f(...)` with own, foreign and open types, enums, `&state`, a block, a module that is not imported |
| `shore.puck` | a harbor that asks how many boats, how much cargo, whether any, whether all, the least and the most | queries over populations and ranges |
| `kinds.puck` | the price of each kind of unit and the area of a shape | `match` as a value |
| `walks.puck` | soundings of a channel walked one by one, in loops and in queries | a loop over the elements of an array, a view and a table |
| `vault.puck` | coins in three places that never add up to more or less, moved with two writes | what a state says of its fields |
| `arms.puck` | an answer that may be missing, chosen in one line with `none` on one side | optional results, `if ... then ... else` |
| `brims.puck` | a difference at the brim of 128 bits, right at every edge | exact arithmetic whose operands and result meet in no one type |
| `midpoint.puck` | the middle of two indices of a view, `(from + to) / 2` | ranges of a sum |
| `tested.puck` | rates, halves and bits, each with tests that branch | tests written like any other body |
| `steps.puck` | the page of an address and what stands before it | addresses that go back |
| `quarters.puck` | the parts of a text that one division gives | a quotient times what it was divided by |
| `crews.puck` | camps whose units heal, each by a script of its own | a population in a struct whose members have scripts |
| `herds.puck` | herds whose moths roam and leave by their own names | a script that takes the name of a member of a population in a struct |
| `locals.puck` | units that a tick gathers, culls and counts, and forgets when it ends | a population as a local |
| `rooms.puck` | the words of a text, each counted, however many there are | `room` from a source, `where T in zeroed`, a list and a map that grow |
| `levels.puck` | the scopes of a program, one within another, in room that a struct brings along | structs that hold views of structs that hold views |
| `cells.puck` | cells that a loop adds and removes while it goes over them, and strips with a rule | populations in a struct and beside facts, names after a removal |
| `widths.puck` | sums, differences and products at the edges of their types, right where a step alone would leave the type | exact width |
| `once.puck` | arguments that count how often they are worked out: once each, however often their value is read | effects in arguments |
| `scripts.puck` | rides, homes, squads and drawings that wait | `script` in structs, arrays and populations, `wait`, `until`, locals that a wait keeps |
| `shop.puck` | the prices of items and what stands on each place of the shelves | `Maps.Map(K, V)` with an enum and a struct for keys, a walk in the order in which they came |
| `fleets.puck` | ships with crews of their own, whose names lead to nobody in another crew | a population in a member of another |
