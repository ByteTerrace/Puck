# Facts that cross a function

**This page ends** when facts stand in [`spec/lang.md`](../../spec/lang.md).

A parameter can say its range, and nothing about the one beside it. `fn left(bag: u32, taken: u32) -> u32 { return bag - taken }` is refused even where each caller has checked.

```puck
fn left(bag: u32, taken: u32) -> u32 where taken <= bag { return bag - taken }
struct Span { low: i32 high: i32 } where low <= high
fn first(v: [Cell], key: i64x3) -> u64 where result <= length(v) { ... }
```

**What it means**
- At a call each fact is proved from what is known there, or the call takes the `else`; a refusal names the fact and what is known. Inside, it holds as if an `if` had asked.
- A struct's fact holds for every value of it: building one proves it, a write to a member proves it again, reading one gives it. Say what an author does who must change both members.
- `result` is proved at each `return` and known after the call.
- A fact is a comparison that the checker can carry today: sums and differences of names, constants, lengths, against each other. No calls, no formulas that only a run could tell.
- It is part of the signature: seen by other modules, in the key of each caller, on the page that `puckc ask` prints, in shaders too.

**Take care of:** a struct in state that a save or a migration brings; a struct behind a reference that another function writes half of; `every`, which must draw arguments that satisfy the facts and not give up; a fact that
no arguments satisfy; what `result` may say for an optional result.

**Measure:** std has helpers that take ranges by hand, `else { return none }` that cannot happen, and conditions that are asked again inside. Count what goes.

## What stands, and what is missing

What stands is in [`spec/lang.md`](../../spec/lang.md#facts). Missing, with the smallest example of each:

- **Facts in `state` and `input`** (`T047` today): `state { s: Span }`. The design: a struct that says facts gets a record of its own in the layout (its facts by member, lane, factor and constant). A
  migration that carried such a struct over checks it at the end (one new op, `mend`): if a fact does not hold, *all* members that its facts name take their start values, since mending one fact can break the next; the
  node notes the path and the count, as `hold` does. A restore checks them too. It changes `Layout.cs`, `Migration.cs`, `StateHash.cs`, and `layouts`, `programs` and `migrations` in `src/node`. Then such a struct may cross in a question
  as well, if the answering world checks what comes in.
- **A write through a view forgets the struct that holds it:** `w.to[w.used] = b  w.used += 1` is refused, since the byte could be `w.used` itself. `let at = w.used  w.used += 1  w.to[at] = b` is proved. Views of one element type cannot
  reach numbers of another, which nothing says yet.
- **What an `else` knows:** `let s = Span(low = a, high = b) else { return Span(low = b, high = a) }`. In the `else`, `b < a` is not known. An `if` says it.
- **128 bits:** `fn apart(a: T, b: T) where T in whole where a <= b` is refused for `i128` and `u128`.
- **Products:** `where y * wide + x < length(map)` only with a constant `wide`.
- **In raw modules** a fact of a struct in memory is believed and not proved, as declared ranges are.
- **`apart(a, b)`,** two parameters that do not overlap (for lanes): nothing here helps with it; facts compare numbers.
- **An index that cannot drift** (unit to cell, cell to unit): `where cell_of[unit_at[c]] == c` speaks of elements. No fact here can say that; it would need one that holds for each index, proved again at each write to either array.
