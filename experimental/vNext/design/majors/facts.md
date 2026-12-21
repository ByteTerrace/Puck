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
