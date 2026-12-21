# Paper: behaviour handed to a function (part 4)

Read at 2f4a1cc8c6; paths under `bootstrap/`. Nothing was built or run.

## 0. The central question, decided

| | Caller's variables | Shaders | Across modules | Code |
|---|---|---|---|---|
| A. Captured by reference | forced into memory, ranges lost | no memory there | works | loads and stores in the loop |
| B. Callee expanded in the caller, checked form | best | yes | **no: only signatures and PIR reach the caller** | a copy a call; the caller's key needs the callee's text |
| C. Captured by value, written ones handed back, version made in PIR | as after a loop | yes | works | a copy a call |

**C.** Between modules travel signatures (`Products/Interface.cs:24`) and PIR (`Products/Build.cs:265`). And a PIR function leaves only at its end (`Lower/Inliner.cs:11`), so "take `n`, give back the new `n`" threads through any body mechanically, as a loop carries its variables (`Lower/Lowering.cs:557`).

## 1. The path: a generic function's version

- Declared: `Front/Checker.Generics.cs:76`. Each choice is checked once, apart from any call: `:301`, `:310`.
- A call finds its choice (`:467`, `:529`), makes the version `name'choice` (`:446`) and queues it (`:461`); then `Checker.Calls.cs:395`.
- Kept: `Checker.Kept.cs:224` `Key`, `:96` `Body`, the deed `Versioned`, done again in `:128`.
- Others see **every** version as an ordinary export (`Build.cs:299`); a module whose bodies do not travel may not export one (`:182`).
- Lowered `Lowering.cs:159`, called `:1213`, linked `Products/Bodies.cs:94`, inlined `Inliner.cs:173`.

Versions by behaviour are endless, so no module can list them: they are made at `Linked`. The precedent for the block itself is the function that a `usual` block makes from its middle, with parameters for what it reads (`Checker.Usual.cs:122`, deed `Copied`).

## 2. What an author writes

**Night Shift** (`worlds/nightshift/moths.puck:65`, `:78`–`:100`). Before:

```puck
let found = stack([Neighborhoods.Near; kept])
...
let work = Neighborhoods.query(
  origin = p, radius = sight, width = sight, excluded = i, budget = 24, ordinal = own.turns + i,
  placed = placed, cells = cells[0..used], found = found,
) else { return false }
let n: u32 in 0..=kept = work.written else { return false }
for k in 0..n {
  let j: u32 in 0..count = found[k].index else { return false }
  neighbors[k] = Flocks.Neighbor(index = j, offset = own.swarm[j].position - p, velocity = own.velocity[j], cohesion = 1, alignment = 1)
}
```

After (the buffer, the count's proof and the second loop go):

```puck
var n: u32 in 0..=kept = 0
let work = Neighborhoods.nearest(
  origin = p, radius = sight, width = sight, excluded = i, budget = 24, ordinal = own.turns + i,
  placed = placed, cells = cells[0..used], most = kept,
  each = (j) {
    if j < count and n < kept {
      neighbors[n] = Flocks.Neighbor(index = j, offset = own.swarm[j].position - p, velocity = own.velocity[j], cohesion = 1, alignment = 1)
      n += 1
    }
  },
) else { return false }
```

**Sorts with a rule.**

```puck
export fn order(ids: &[u32], before: fn(a: u32, b: u32) -> bool) { ... if before(a = ids[k], b = id) { ... } ... }

Sorts.order(ids = hand[..], before = (a, b) { a < size and b < size and deck[a].rank < deck[b].rank })
```

**A shader.** One march, any scene:

```puck
export fn march(from: float32x3, way: float32x3, far: fn(at: float32x3) -> float32) -> float32 {
  var gone: float32 = 0
  for _ in 0..64 { gone += far(at = from + way * gone) }
  return gone
}

let t = Rays.march(from = eye, way = ray, far = (at) { min(ball(at = at), at.y - floor) })
```

**Two mistakes**

```
each = (j) { if j == mine { return } ... }
error T044: `return` cannot leave a block handed to `nearest`
  note: The block runs inside `nearest`, once for each call of `each`.
  help: Put the rest under `if not (...)`.

let kept_rule = before
error T045: `before` can only be called or handed on
  note: Behaviour exists while compiling. No variable, field, result or array holds it.
```

A counter without its guard gets R001 and the note "This block runs an unknown number of times."

## 3. What it becomes

**Checker.** A new type, `Ty.Behaviour(names, parameters, result)`. In the callee, `before(a = …, b = …)` is a call whose arguments `Fit` the parameters; its result has the range that the type says. The callee is checked once, without knowing a block. After such a call it forgets memory, as `Told` does (`Checker.Calls.cs:581`): the block may write what a view shows.

In the caller, the block is bound like a loop's body of unknown turns: `Havoc`, a clone of the flow, the statements, the old flow, `Havoc` again (`Checker.Statements.cs:1387`, `:1413`). If the call hands over anything writable, memory is forgotten before the block too. The block becomes a function `steer'each1` of the variables that it writes, those that it reads, and its own parameters. It returns the written ones and its value.

**PIR**, with one new part on `Function` and one on `Call`:

```
fn @nearest(%origin…, %most: u32) -> (…) effect sim takes @each(u32) -> () { … call @each(%j) … }

%work…, %n2 = call @Neighborhoods.nearest(…) with @each = @steer'each1 carry (%n) given (%own, %p, %neighbors…)
```

**Expansion**, once, after linking and before `WorkedOut`: copy the callee as `Neighborhoods.nearest'steer'each1`, append carried and given parameters, thread the carried ones through each `If` and `Loop` that holds a call of `@each`, and replace that call. Given values need no threading. A behaviour handed on is the same step again. After it only plain functions are left, for the interpreter, machine code, shaders, trials and prices. Names are cut at `'`, so messages say `nearest`.

Ordering: the call must stand alone, as one with `&state` must (`Checker.Calls.cs:601`). So the block is bound once, and nothing beside it sees a half-changed variable.

**Cost.** A version has one call site, so it is inlined up to 256 operations. A callee with `stack` never is (`Inliner.cs:174`): `nearest` stays a call, the block goes into it, and captures travel as arguments.

## 4. Files

- `Parser.cs:1855`, `Formatter.cs`: `(names) { … }` only as a named argument's value; `fn(…)` as a parameter's type.
- `Types.cs` (part 1's): one case. `Interface.cs` (part 3's): its code; such an export has no machine form, as a shader's has none (`Build.cs:262`).
- `Checker.Calls.cs`, new `Checker.Behaviour.cs`; `Checker.Kept.cs`: `Spell`, a deed; `Checker.Generics.cs` (mine).
- `Pir/Model.cs`, `Text.cs`, `Verifier.cs`: `takes`, `with`. New `Lower/Behaviour.cs`, called from `Bodies.cs` and `X64/Linker.cs:47`.
- `Lower/Values.cs:397`: calls with blocks are never merged.
- `Laws/RangeWitness.cs:319`, `WitnessLaws.cs`, `Explain.Codes.cs`, `spec/lang.md`, `spec/pir.md`.

## 5. How it can be wrong

1. **A variable's old range survives the call** (skip the second `Havoc`). `front/ranges-hold`, with a drawn block that writes a caller's variable. By a little: forget all but the last written variable.
2. **One arm forgets to thread**: the version gives the carried value from before the `if`. Cases in `ExtractionLaws.Fixed`, each beside its loop written by hand.
3. **Two equal calls become one**, since a callee over plain values is `pure` by itself (`Values.cs:397`) and its block counts. `Fixed`: the same call twice doubles `n`.

And `front/one-declaration`: an edit of the callee's body renews the caller's machine code, not its check.

## 6. What the page has wrong

- **`sort(items: &[T], …)` over cards cannot be written.** `T` is a number type with lanes. Structs as `T` are a part of their own, and not needed: sort *indices*; the block reads what is in scope.
- **"As types and lanes make versions now"** does not hold across modules (1).
- **`Neighborhoods.pairs` does not exist.** `Crowds.pairs` does, and no world uses it. Night Shift uses `query`, which keeps the *nearest*, so its buffer moves into the library; a plain visitor would change what moths do.
- **"What the loop by hand costs. Prove it by the images"** holds only for callees without `stack`. For the others: the same body plus one call; compare prices.
- **A counter in a block has no known number of turns**, so authors need `if n < kept`. A bound in the type (`fn(j: u32) bound most`) could end that, later.

I would decide: no `return`, `break` or `continue` out of a block (a library that can stop takes `-> bool`); a block's last value is its result; no views or references among a behaviour's parameters at first, so that none escapes the callee's `stack`; naming a function as the argument counts as a call of it, so that E004 still finds recursion.

**From part 3:** how `Interface.cs` writes a parameter that is not a value.

**This page ends** when its part is built; what is true then stands in `spec/`.
