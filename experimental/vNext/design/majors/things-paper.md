# Paper: the same code for any type (part 11)

Paths are under `bootstrap/Compiler/` unless they start elsewhere. I read part 4 at 5483a262e0 but did not build it. `puckc check` passes the "before" programs and the bodies of `place`, `best` and `order`, each with one struct in place of `T` and a named function for the block. Nothing open in `T` has run.

## 0. The question, decided: PIR with an open type

- **The checked form does not last.** The shelf keeps the interface and printed PIR (`Products/Shelf.cs:153`). With the other way, a cold build checks `Sorts` again for each user.
- **Keys.** A caller's check relies on a digest of the signature (`Products/Interface.cs:111`). With the other way, each edit inside `order` checks every caller again.
- **A `T` only moves.** The checker already has such a value: an enum has `Leaves` but no `Pir` (`Front/Types.cs:193`, `:186`), so arithmetic is refused.
- **One road serves both.** `Behaviours.Placed` runs after linking, before inlining and in the interpreter (`Bodies.cs:107`, `Inliner.cs:60`, `Pir/Interpreter.cs:18`, all on their branch). I close the callee over `T` first; then their code sees an ordinary function.

An open function is therefore one ordinary function with one key and one export, not a `GenericSymbol`. Part 4 did not touch `Checker.Generics.cs`, and I need only its reading of `where`.

## 1. The path: an element of `[Card]`

| Stage | Where |
|---|---|
| `where` | `Front/Checker.Generics.cs:76`, `:169` |
| Element, stride | `Front/Checker.Views.cs:498`, `Types.cs:69` |
| What a write leaves known | `Front/Facts.cs:79` |
| Call, here and elsewhere | `Front/Checker.Calls.cs:395`, `:740` |
| Kept bodies | `Front/Checker.Kept.cs:224`, `:361`, `:390` |
| Other modules | `Interface.cs:129` |
| Lowered leaf by leaf | `Lower/Lowering.cs:834`, `:854` |
| Struct per lane count, the model for `Queue(Card)` | `Front/Checker.Structs.cs:46` |

## 2. What an author writes

**The first and the best by a rule.** The concept worlds write "first free" by hand six times: `hearthlight/rules.puck:201`, `:206`, `:211`, `:216` and `ambertide/rules.puck:290`, `:749`. Most fold over a reversed list. "Nearest seen foe city" is `hearthlight/rules.puck:529`. Before, in vNext:

```puck
fn free(of: [City]) -> u32? {                // again for units, towers, raiders
  for i in 0..length(of) bound 4294967295 { if of[i].owner == 0 { return i } }
  return none
}
fn target(of: [City], mine: u8 in 1..=4, seen: [bool; 1024], at: u16) -> City? {
  var best: City? = none
  for i in 0..length(of) bound 4294967295 {
    let c = of[i]
    if c.owner == 0 or c.owner == mine or not seen[c.cell & 1023] { continue }
    if let b = best { if apart(a = at, b = c.cell) >= apart(a = at, b = b.cell) { continue } }
    best = c
  }
  return best
}
```

After:

```puck
let slot = Lists.place(of = cities, that = (it) { it.owner == 0 }) else { return }
let goal = Lists.best(
  of = cities,
  that = (it) { it.owner != 0 and it.owner != mine and seen[it.cell & 1023] },
  before = (a, b) { apart(a = at, b = a.cell) < apart(a = at, b = b.cell) },
) else { return }
```

Once, in std:

```puck
export fn place(of: [T], that: fn(it: T) -> bool) -> u32? where T in any {
  for i in 0..length(of) { if that(it = of[i]) { return i } }
  return none
}
export fn best(of: [T], that: fn(it: T) -> bool, before: fn(a: T, b: T) -> bool) -> T? where T in any {
  let at = place(of = of, that = that) else { return none }
  var found = of[at] else { return none }
  for i in u64(at) + 1..length(of) {
    let it = of[i]
    if that(it = it) and before(a = it, b = found) { found = it }
  }
  return found
}
```

**`Sorts` on the things themselves.** Before: 13 lines for each struct, or keys, ids and two rooms for `by_key`. After:

```puck
Sorts.order(of = hand, before = (a, b) { a.rank < b.rank })

export fn order(of: &[T], before: fn(a: T, b: T) -> bool) where T in any {
  for i in 1..length(of) bound 4294967295 {
    let held = of[i]
    var free: u64 = i
    while free > 0 bound 4294967295 {
      let left = of[free - 1] else { break }
      if not before(a = held, b = left) { break }
      of[free] = left else { break }
      free -= 1
    }
    of[free] = held else { return }
  }
}
```

Above about 24 elements it merges indices, then moves each thing once.

**A queue.** Before: `struct Queue`, `push` and `pop` for each thing that waits. After:

```puck
export struct Queue { items: [T; 32] first: u32 in 0..32 = 0 count: u32 in 0..=32 = 0 } where T in any
export fn push(to: &Queue(T), it: T) -> bool where T in any { ... }

state { orders: Queues.Queue(Order) calls: Queues.Queue(Call) }
```

**Two mistakes**

```
if it.rank > found.rank { ... }
error T047: `T` has no member `rank` here
  note: `T in any` stands for every type. This function can move, keep and compare it.
  help: Take the rule from the caller, as in `before: fn(a: T, b: T) -> bool`.

Sorts.order(of = squads, ...)
error T011: `Squad` cannot stand for `T` of `order`
  note: Its member `path` is an array, which must stay in place.
  help: Sort indices, and read `squads[a]` in the block.
```

## 3. What it becomes

```
fn @place(%of: ptr, %n: u64) -> (u32, bool) of T takes @that(T) -> (bool) {
  ... %p = indexed %of, %i * size(T)   %it: T = load %p   %y = call @that(%it) ... }
%at, %some = call @Lists.place(%cities, %n) with T = {u16, u8, u8}, @tick'block1

fn @Lists.place'City'tick'block1(%of: ptr, %n: u64) -> (u32, bool) {
  ... %p = indexed %of, %i * 4   %it.0: u16 = load %p   %it.1: u8 = load %p + 2 ... }
```

- **Checker.** `Ty.Open` has one leaf of a new `Kind.Open`. A call finds `T` from its arguments and closes the signature; then it is an ordinary call.
- **PIR.** Sizes and member places that hang on `T` name a layout instead of a number. Closing copies the function, puts leaves for each open value and works those numbers out.
- **`Queue(Order)` in state** is an ordinary struct, made in the checker as `Box(3)` is. State, saves, hashes and `why` see nothing new.
- **Interface.** Code 18 is `T`; 19 is a struct with its argument.

**What a body may do with a `T`:** copy, store, pass, return (also as `T?`), hand to a behaviour or to another open function, and `==` and `!=`. Equality needs no word: `puckc` accepts it today for structs with floats, vectors, optionals and payload enums.

Refused:
- members, `<`, arithmetic and conversion;
- `stack([T; n])`, since a `rank: u8 in 1..=13` has nothing to start with (A003);
- a variable of type `T?`, which is packed into words by size (`Types.cs:117`).

**What `T` may be:** numbers, vectors, `bool`, enums, member names (1), and structs of these, with facts (3) too, since only whole values move. Not a struct with an array or a script, which stay in place, nor an optional, whose `none` would mean two things.

**`every`** draws `u32` for `T`. A body that only moves and compares cannot tell types apart (Reynolds 1983; Bernardy, Jansson and Claessen 2010).

## 4. Files

- `Types.cs`, new `Checker.Open.cs`, `Checker.Generics.cs` (the word `any`), `.Structs`, `.Calls`, `.Views`, `.Kept` (`Spell`), `Bound.cs` (`Advance`)
- `Formats/Kinds.cs`; `Interface.cs` (18, 19); `Build.cs` (no machine form, as for `fn(...)`)
- `Lowering.cs`; `Pir/Model.cs`, `Text.cs`, `Parser.cs`, `Verifier.cs`; new `Pir/Closed.cs`; one line in `Pir/Behaviours.cs`
- `Laws/`, `Explain.Codes.cs`, `spec/lang.md`, `spec/pir.md`, `src/std/sorts.puck`, new `lists.puck` and `queues.puck`

## 5. How it can be wrong

1. **A range, by a little.** `T` takes the range of the first argument, and the second is not held to it. `front/ranges-hold`, with drawn open calls.
2. **A size, by a little.** The stride ends at the last leaf: 5 instead of 8 for `{u32, u8}`. `ExtractionLaws.Fixed`, and a new law: the closed function is the PIR of the one written by hand, but for names and loop limits.
3. **A version known by its name alone.** `Card` gains a member and keeps the old copy. `front/one-declaration`, `build/callee-edits`.

## 6. What the pages have wrong, and what I would decide

- There are four concept worlds, not five. The hand-written loop stands in two of them.
- Steps 3 and 4 (lanes) share nothing with this. Lane versions are checked one by one (`Checker.Generics.cs:310`), so the arm that cannot run is simply not bound. I would do them last.
- `any` is the right word. One type parameter at first, as T040 says today; PIR takes a list from the start, for `map` from `[T]` to `[U]`.
- **Capacity as a parameter** needs a third thing to hand over, a number, and in the checker a name with a range instead of a literal. The layouts of section 3 already allow it.
- **It serves** the lifts' queues, "near ones first" and tables of rules. **It makes harder** the code budget: one copy for each type and rule.

## 7. What I need from part 4

All of it from 5483a262e0, except the first:
1. **Their next step**, the list of what a call hands over. `Thread` and `Placed` must ask that list, not `With.Count` and `Takes.Count`.
2. Room for one line of mine before `Thread` reads `callee.Takes`.
3. `Hollow` and the export refusal extended to open functions, which I can do.

**Before that stands I can build:** `Ty.Open`, `where T in any`, finding `T`, codes 18 and 19, `Closed.cs` with its law on PIR text, and structs open in `T` in state. Only blocks over a `T` wait.

**Order:** functions over `[T]`; `Lists` and `Sorts.order`; structs in state; functions over `&Queue(T)`; lanes.

---

**Outstanding:** everything above is design; part 4's author's claims are unchecked by me. With the go I merge their branch.

**This page ends** when its part is built.
