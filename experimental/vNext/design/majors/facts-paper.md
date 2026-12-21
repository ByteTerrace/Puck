# Paper: facts that cross a function (part 3)

Read at 2f4a1cc8c6; paths under `bootstrap/`. Nothing was built or run.

## 0. The central question, decided

One fact crosses functions and modules already: the end of a result, `-> u64 in 0..=length(keys)`. It is a relation, not a range, and it is proved at `return`, known after the call and written in the interface. This part makes that one general and deletes its special form (`ResultEnd`, `Front/Bound.cs:241`).

**A fact is data:** `sum of ±names + constant <= 0`, where a name is a parameter, a member of one, its length, or `result`. `==` is two of them, `and` a list. This is what `Learn` takes and `Proves` answers, so a fact that can be written can also be carried. It is not a stored expression: numbers travel in an interface, compare as equal, and need no source.

## 1. The path: a result's end

| Stage | Where |
|---|---|
| Declared | `Front/Checker.cs:1118` `Ended`: finds the parameter, sets `f.End` |
| Enters a body | `Front/Checker.Statements.cs:227` `Code`: a new `Flow`, then `Introduce(p)` for each parameter. Only ranges enter |
| Proved at `return` | `Checker.Statements.cs:1660` `AtEnd`, by `Proves` (`Checker.Views.cs:331`); a callee's end handed on: `Passes`, `:1657` |
| Known after a call | `Checker.Calls.cs:545` `Ending`, `:563` `EndsAt`: the argument stands for the parameter, then `Learn` (`Checker.Views.cs:344`) |
| Optional result | kept beside the call in `ending` (`Checker.Calls.cs:542`) until it is opened |
| Kept bodies | `Checker.Kept.cs:362` `Signed` puts it in the key of each caller |
| Other modules | `Products/Build.cs:305`, `Interface.cs:184` and `:258`, `Relied.cs:47` |
| Held as fact | `Flow.facts`, `.sums` (`Facts.cs:38`, `:48`); a name in memory by its `Spot`, `:70` |

Nothing reaches PIR but ranges: a fact narrows them at the entry, and Lowering writes those as `prove`. So machine code, shaders and the interpreter need no line.

## 2. What an author writes

**The page's own.** Today it needs `else`, `sat`, or an `if` inside:

```puck
fn left(bag: u32, taken: u32) -> u32 where taken <= bag { return bag - taken }

if taken <= bag { show(n = left(bag = bag, taken = taken)) }
let rest = left(bag = bag, taken = asked) else { return }
```

**std, `Crowds.first`** (`src/std/crowds.puck:82`). Before, with the comment that callers validate, and that the fallback is unreachable:

```puck
fn first(keys: [u64], from: u64 in 0..=most_balls, to: u64 in 0..=most_balls, key: u64) -> u64 in 0..=most_balls {
  ...
    let here = keys[middle] else { return to }
```

After. The comment, the fallback and a branch in the loop go:

```puck
fn first(keys: [u64], from: u64, to: u64, key: u64) -> u64
    where from <= to and to <= length(keys) and from <= result and result <= to {
  ...
    let here = keys[middle]
```

**Night Shift** (`worlds/nightshift/moths.puck:88`): `query` returns a struct with `written`. With `where result.written <= length(found)` in `Neighborhoods`, the line

```puck
let n: u32 in 0..=kept = work.written else { return false }
```

becomes `let n = work.written`. The `else` for `found[k].index` stays: that number is whatever the caller placed.

**A struct:**

```puck
struct Span { low: i32 = 0 high: i32 = 0 } where low <= high
fn size_of(s: Span) -> u32 { return s.high - s.low }

s.high = 9                            // proved against s.low
s = Span(low = s.low + d, high = s.high + d)      // both at once
```

**Two mistakes**

```
error R020: Cannot prove `taken <= bag`, which `left` needs
  note: Here `asked` is 0..=99 and `bag` is 0..=10.
  help: Ask first with `if asked <= bag`, or give the call an `else`.

s.low += d
error R021: Cannot prove `low <= high` of `Span` after this write
  help: To change both, write them together: `s = Span(low = ..., high = ...)`.
```

## 3. What it becomes

All of it in the checker, with no new Bound form.

- **Entry:** `Learn` each fact, and `Narrow` the ranges (`Checker.Expressions.cs:2719`).
- **Call:** put the arguments in, then `Inside` (`Checker.Views.cs:415`), which proves, or takes the `else`, or refuses. An argument that is not a name is kept in one first, only where the fact needs it.
- **`return`:** the value stands for `result`. For `T?` the fact speaks of the value when there is one; `none` proves nothing and gives nothing.
- **Struct, reading:** a value of a struct with facts gives them to its members where it comes in: parameter, `let`, call, `match`. In memory, reading a member that a fact names learns it between the two spots.
- **Struct, writing:** `Build` proves; a member's write proves the facts that name it. A reference to such a member (`&s.low`, a view on it) is refused, since a callee could write half. A reference to the whole struct is safe: its writer is held to the same.
- **Start values** must satisfy the facts, or the declaration is refused. So zeroed memory and `stack(T)` are right.
- **A fact that nothing satisfies** is found at the declaration, where ranges alone show it. The rest is found by `every`.

## 4. Files

- `Parser.cs:593`: `where` and a name and `in` is a clause for types, any other `where` is a fact. A struct may have one after its `}`. `Formatter.cs:191`.
- `Bound.cs`: `Fact` replaces `ResultEnd`. `Types.cs` (part 1's): `Record.Facts`.
- New `Checker.Facts.cs`: declare, put in, prove, learn. Hooks in `.Statements` (`Code`, `AtEnd`, a member's write), `.Calls`, `.Views`, `.Structs`, `Checker.Kept.cs`.
- `Interface.cs` (mine): facts under a flag, written only where there are some.
- `Formats/Layout.cs:76`, `Migration.cs:219`, `src/node/migrations.puck`: see 6.
- `Products/Trials.cs:117`: draw in order, each within what the facts leave of its range.
- `Laws/RangeWitness.cs`, `WitnessLaws.cs`, `ExtractionLaws.cs`, `FrontLaws.cs`, `Explain.Codes.cs`; `spec/lang.md`, `abi.md`, `layout.md`.

## 5. How it can be wrong

1. **By a little:** the callee learns `taken < bag` where `taken <= bag` was proved. `front/ranges-hold`, with drawn functions that carry facts and callers that stand exactly at the end.
2. **A fact outlives a write:** `s.high` is written, and the callee's `low <= high` from before is still believed. `ranges-hold` with drawn writes to members, and a call that takes `&s` between.
3. **A fact is lost between modules or in a kept body:** the callee's `where` is loosened, and the caller is not checked again. `front/one-declaration`, and a case in `ReliedLaws`.

## 6. What the page has wrong

- **"A write to a member proves it again" does not reach a migration.** `Hold` cuts each member to its range alone (`Migration.cs:219`), so a live edit that adds `low <= high` can bring a pair that breaks it. My decision: the facts are part of the struct's layout, and a value that breaks one after migrating gets the start values of the members that the fact names. The node counts them as it counts cut numbers. This changes the layout format, for structs with facts only; the owner should hear it.
- **Fixed-point is not carried today.** `NarrowExact` narrows ranges of fixed values and learns no relation. `Boxes.Box`, `least <= greatest`, is what authors would write first. The raw numbers are integers, so it can work within one type; I would build it second, and say no until then.
- **Less goes from std than hoped.** I found three fallbacks that say they cannot happen: `Crowds` (three searches under one comment) and two in `Segments`, which rest on products and slopes that no fact here can say. Of Night Shift's five `else`, one goes. The gain is in what authors no longer write, and in three binary searches without a check in the loop.
- **`result` in `every`** needs nothing: the fact is proved.
- **Shaders:** facts work there, the `else` does not.
- **`-> u64 in 0..=length(v)` stays** as the short way to say it, and makes the same `Fact`.

**With part 4:** a block may have facts on its parameters through its type, `fn(j: u32) where j < length(v)`. Not in the first hour; the encoding leaves room.

**Order:** parameters and results (which replaces `ResultEnd`), then calls across modules, structs in locals, structs in memory, migration, fixed point. The first two are useful alone.

**This page ends** when its part is built; what is true then stands in `spec/`.
