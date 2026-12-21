# Populations: the paper

**This page ends** when the lead has read it and [populations](populations.md) says what was settled.

## 1. The path

What is closest is a state array of structs, `bugs: [Patrol; 6]`.

| Stage | Where |
|---|---|
| Parse the type | `Front/Parser.cs:1028` closes an `ArrayType` |
| Resolve it | `Front/Checker.cs:1303` `Stored` makes `Ty.Array`; `:1902` `Field` declares the field with its default |
| Lay it out | `Front/Types.cs` `ToLayout`; `Checker.cs:2009` `Layout` makes the `LayoutDescriptor` that names the plan |
| Read a field | `Checker.Expressions.cs:857` gives `StateAddress`, `:1313` `Indexed` proves the index and advances, `:892` `Remembered` makes a `MemoryRead` |
| Point into it | `&bugs[i]` is a `Ty.Ref`; `HeldPlaces.cs` ends a reference into an enum's payload when the enum is written |
| Loop | `Parser.cs:1376` `Counted`, `Checker.Statements.cs:1459` `For` makes a `Count` |
| Lower | `Lowering.cs:825` the address, `:834` the read, `:489` the write |
| Other modules | `Products/Interface.cs:162` |
| Trials and planting | `Products/Arguments.cs:108` |
| Save | `Formats/StateHash.cs:74` and `Formats/Migration.cs:503` know pools already |
| Node | `src/node/layouts.puck:232` refuses kinds 19 and 20 |

## 2. What an author writes

- `flock: [Sheep; ..=8]` in `state`: at most 8 sheep, none at first.
- `flock.Id` is the type of a member's name. It starts as nobody's name. Two can be compared.
- `flock.add(sheep)` gives `flock.Id?`, `none` when it is full.
- `flock.remove(id)` says whether there was one.
- `flock[id]` is a place that may not be there, like an optional: `let s = flock[id] else { ... }`, or `if let s = &flock[id] { ... }` to change it.
- `for (id, s) in &flock { ... }` goes over those that live. Without `&` it only reads. `for s in flock` leaves the name out.
- `flock.count` is how many live.

Everything hangs on the population's name, so no new word can clash with an author's own `add` or `remove`.

**Meadow**, which finds the free place by hand today. `enter`, `begin` and `tick` take 38 lines now, and 27 so:

```puck
state {
  flock: [Sheep; ..=room]
  leaving: flock.Id      // the sheep that the other strip is asked to take
  gone: u32 = 0
}

export fn enter(own: &State, from: asker in 0..1, sheep: Sheep) -> bool {
  let _ = own.flock.add(sheep) else { return false }
  return true
}

begin { for i in 0..born { flock.add(Sheep(at = i * 0.5, pace = 0.02 + i * 0.01, mark = i + 1)) } }

tick {
  if let taken = beyond.answer {
    if taken {
      flock.remove(leaving)      // From now on it is the other strip's.
      gone = wrap(gone + 1)
    } else if let sheep = &flock[leaving] {
      sheep.at = width
      sheep.pace = -sheep.pace
    }
  }
  for (id, sheep) in &flock {
    if beyond.waits and leaving == id { continue }
    sheep.at = clamp(sheep.at + sheep.pace, 0, width)
    if sheep.at == 0 { sheep.pace = abs(sheep.pace) }
    if sheep.at == width and sheep.pace > 0 {
      if beyond.ask(sheep = Sheep(at = width, pace = -sheep.pace, mark = sheep.mark)) { leaving = id }
    }
  }
}
```

**The pinball table** has `silver` and `gold`, and writes each step twice. With `balls: [Field.Ball; ..=2]`:

```puck
for (id, ball) in &balls {
  let rolled = Field.roll(ball = ball, left = left, right = right)
  if rolled.lost { balls.remove(id) } else { balls[id] = collect(own = &state, ball = rolled) else { continue } }
}
if balls.count == 0 { drain() }
```

**Missiles that follow a target**, which nobody writes by hand twice:

```puck
struct Missile { at: fixed64x2 by: fixed64x2 target: foes.Id }
state { foes: [Foe; ..=64] missiles: [Missile; ..=32] }

tick {
  for (id, m) in &missiles {
    let foe = foes[m.target] else {      // Gone, also if another took its place.
      missiles.remove(id)
      continue
    }
    m.by = Vectors.mix(a = m.by, b = foe.at - m.at, t = 0.1)
    m.at += m.by
    if Vectors.within(a = m.at, b = foe.at, r = 0.5) {
      foes.remove(m.target)
      missiles.remove(id)
    }
  }
}
```

Two mistakes:
- `let s = flock[leaving]`: ``T032: `flock[leaving]` may be gone``. Help: ``Add `else { ... }`, or use `if let`.``
- `flock.remove(id)` and then `s.at`: ``` `s` ended at `flock.remove(...)` ```, the message that `HeldPlaces` gives for payloads.

## 3. What it becomes

The checker expands all of it. No new expression and no new statement.

- `Ty.Population(T, N)` is a struct in memory: `[u64; W]`, `[u32; N]`, `[T; N]`. These are the offsets of `Measure.Pool`, so `InMemory` gives the struct and
  `ToLayout` a `PoolType`. The interpreter, lowering, trials and planting need nothing.
- `flock.Id` is a struct of two `u32`, slot and generation, with `HandleType` as its layout.
- `flock[id]`: slot below N, its bit set, its generation the same. Then the slot's range is proved by the branch and not trusted from a save. The place is a
  `MemoryRead`, and a reference is a `HeldPlace` whose owner is the population instead of an enum.
- `add`: a `Count` over words, then over the bits of the first with room; bit, generation, whole member. `remove`: bit, zero bytes.
- The loop: one `Count` of N turns, so `break` and `continue` mean what they say. Each turn takes the next bit of a copy of the occupancy, made before the loop, and
  asks whether it still lives. What is added while going is not visited, whatever slot it gets. Only a body that both removes and adds, itself or by a call that gets
  `&State`, also copies the generations, since a slot may change hands under it.

## 4. Files

`Types.cs` (mine): the two types. `Parser.cs`, `Formatter.cs`: `..=N` as an array's length, `(id, m) in`. `Checker.Populations.cs`, new: all of the expansion.
`Checker.cs` `Stored`; `.Expressions` select and index; `.Statements` `For`; `Bound.cs` `HeldPlace.Of` becomes a `Ty`; `HeldPlaces.cs` follows; `Checker.Kept.cs:407` spells
the types. `Interface.cs`: two kinds beside 5. `Symbols.cs`, `Rename.cs`: names inside `flock.Id`. `src/node/layouts.puck`: both kinds. `Explain.Codes.cs`, `spec/lang.md`.

## 5. How it can be wrong

A law `front/populations` runs drawn lists of add, remove, read and loops against a plain model, in the interpreter and as machine code, at N = 1, 63, 64, 65, and holds
each state to `StateHash`. It catches these plants:

1. The generation is not asked: a removed member's name reads who took its slot.
2. Wrong by a little: the last word of the free search has one bit too many, so N = 65 gives slot 65. `front/ranges-hold` learns the form too.
3. `remove` leaves the bytes. `StateHash` refuses the state: "free pool slot contains nonzero bytes".

## 6. What the page has wrong, and what I would decide otherwise

- `..256` leaves 256 out everywhere else in the language. So `..=256`, and `..256` is refused with that fix.
- The ground is laid in `Formats`, but not in the node: its layout reader and its walk over a block need both kinds. So its image changes, and the save law must run.
- "Images of node do not change" cannot hold for this part, then. Those of std and of worlds without a population will.
- Say what a loop does with a member that is added meanwhile. Slot order would visit it or not by luck, so: never.
- Shaders see a slot by its number, as `shown(flock[slot])` that may be `none`: a pass draws N instances and the vertex stage drops the empty ones. A tight list costs a
  copy per frame. I would leave that to part 8.
- Not in the first hour: a population as a parameter, as a local, or inside a member. Functions take `&State`. `every` over a population waits for the first of these.
- A body that crosses to another world goes as a plain value without names, as the sheep do. What it would need: the receiver's `flock.Id` in the answer, and a rule for
  names of what stayed behind (`none`).
- To part 2: a script's frame lies in the same block, so it may keep `flock.Id`. To part 5: a loop over a population works on slots under a mask. To part 3: a fact on `Id`
  must not outlive `remove`.
