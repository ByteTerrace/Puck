# One tick on several cores: the paper

Line numbers are those of `majors` at f678c984cc.

## Today

**No tick reaches a worker.** `turn` (`scheduler.puck:1522`) runs the worlds one after another: `advance` :1262, `compute` :1210, `Plans.advance` (`plans.puck:869`), which calls `beat`. All of it is on the launcher's own thread. `host.thread` (`host.puck:333`) serves only the node's worker, window, frame and save threads.

**A loop** is `Count` (`Bound.cs:210`), then `Counted` and `Loop` (`Lowering.cs:520`, `:558`), then PIR `Loop` (`Model.cs:309`). `Build.cs:265–267` links, folds and inlines it.

## What a split loop becomes

A new `Lower/Split.cs` runs between `WorkedOut` and `Inliner`, for machine code only. The interpreter keeps the loop as written, so it stays the judge.

- **Body:** a function `(context, from, to)`. The context is a `stack` of the caller with the captured values.
- **Call:** one new PIR instruction, `split @body, %context, %count, grain`. `sim` code may not take a function's address, and price, stack depth and interpreter must all see the body.
- **Sums, least, greatest:** each range keeps its own and merges it with one atomic step. Sums wrap, because part of a proved sum need not fit.
- **Leaving early:** a step that leaves records the least index. Later ranges stop and earlier ones finish. The caller then runs that one step again to get its values.

## Three programs

**1. Moths, `steer` (`moths.puck:65`).** As written it is not free: two buffers outlive a step. Moving two lines frees it.

```puck
// before
let found = stack([Neighborhoods.Near; kept])
let neighbors = stack([Flocks.Neighbor; kept])
let next = stack([fixed64x3; count])
for i in 0..count { ... else { return false } ... next[i] = steering.desired * 1.5 }

// after
let next = stack([fixed64x3; count])
for i in 0..count {
  let found = stack([Neighborhoods.Near; kept])
  let neighbors = stack([Flocks.Neighbor; kept])
  ... else { return false } ... next[i] = steering.desired * 1.5
}
```
```
%c = stack N                     ; captured values, and the least index that left
split @steer.76, %c, 256, 3
%left = load u32, %c + leaves    ; below 256: run that step again, and leave as it does
```

**2. Moths, flight (`moths.puck:143`).** Free but for one sum.

```puck
for i in 0..count {
  let p = fly(walls = house.walls[..], p = swarm[i].position, velocity = velocity[i])
  swarm[i].position = p
  let at = Greenhouse.tile(at = (p.x, p.y))
  if light.glow[at.y][at.x] >= Light.power / 2 { safe += 1 }
}
```
```
split @tick.143, %c, 4096, grain      ; each range ends: atomic.add u32, %c + safe, %mine
```

**3. Drift (`cells.puck:33`, `:42`).** Neither is split.

```puck
for i in 0..count { ... motes[i].pos = ... keys[i] = ... ids[i] = i }   // free, but the whole tick is 2 us
for i in 0..count { motes[ids[i] & (count - 1)].rank = i }              // not free: two steps can name one mote
```

`puckc ask` says why: "Runs on one core: `found`, declared on line 65, keeps values from one step to the next. Declare it inside the loop."

## Which loops, and the price

I timed one hand-over to one thread on this PC, there and back: 0.3 µs if it spins (90%: 3.4), 10 µs if it sleeps (90%: 21.5). The Deck is not measured.

From the board, a moth's step costs about 1.9 µs, so `steer` takes about 0.5 ms in every sixth tick. `rebuild` stays serial at 20 µs. Expected on the Deck with four cores: 0.15 ms. With 4,096 moths: 8 ms becomes 2.2.

- **Compiling:** `Cost.Time` prices the body as a function of its own. Below 40 µs for the most steps the loop allows, nothing is split and the image does not change.
- **Running:** the count is known only then. The grain is a constant worth about 5 µs, and at two grains or fewer the caller runs all.
- **Admission:** `Longest` (`Compose.cs:154`) counts every step on one core. `puckc prices` adds a line for four.

## What the host gains

World code never sees the host table. So images get a fourth import kind, a slot that `map.puck:141` fills with the stub's `split`. The table gains one entry, `team(helpers, stack) -> u32`, called before `seal` (`scheduler.puck:2262`).

There is one job at a time. Ranges are claimed by an atomic add, and the caller claims too. `split` returns when all ranges have *finished*, so saves, hashes and other worlds never see half a loop. If the job is taken, as for a split inside a split, the caller runs all steps. Helpers spin briefly, then sleep.

## A fault inside a range

Today `ud1` ends the process (`win/os.puck:787`). In a helper, the handler returns to the start of its range and records the text and the index. Earlier ranges finish, later ones are dropped. `split` then raises the least one on the tick thread, as the plain loop would. Holding it to one world stays a single place, there.

## Three faults to plant

1. `Apart` calls a loop free whose steps meet eight apart. *Law:* the interpreter runs ranges shuffled, with drawn grains, against the loop as written.
2. The first step to leave wins, not the least. *Same law*, with two leaving steps.
3. The host returns when ranges are claimed, not finished. *Law on the machine:* a delayed helper, one to eight cores, equal state hashes.

## The form I need from `Apart`

Asked of a PIR loop before inlining, looking into callees:

```csharp
Free(long? Within,                     // null: any two steps; 8: only steps fewer than 8 apart. I need null
     Seq<Gathered> Gathers,            // carried value, sum | least | greatest
     Seq<(Value A, Value B)> Unless,   // ranges to compare before the loop
     Seq<Value> Writes, bool Leaves)   // what it writes; whether a step can leave
Meets(Instr First, Instr? Second, string Why)
```

`Unless` matters to both of us: `lang.md:807` lets writable views overlap, so two view parameters are never free without that comparison. If a step can leave, I split only when `Writes` are buffers of this function that nothing reads afterwards.

## What the page has wrong

- "Calls the host with it": it cannot; see above.
- Order by range is not needed. Sums of `fixed64` are free too, since they add raw integers.
- "The author writes nothing" holds only where scratch is declared inside the loop. Night Shift needs those two lines.
- The README prefers expanding in the checker. Here that would lose the judge.
- Nothing compares a world's `stack bytes` with the thread that runs it. Helpers need that check, and so does the tick thread.
- `pir.md` §3.4 says that one thread runs a world's tick.

## For the fresh run

- **Files:** new `Split.cs`; `Pir/` (model, text, parser, verifier, rewrite, interpreter); `X64` selector, emitter and linker; `Cost.cs`, `Build.cs`, `Compose.cs`; `Pkm.cs`, `Abi.cs`; stub `pkm`, `map`, `host` and both `os` (core count); one call in the scheduler.
- **Shared:** `Build.cs` (5 and 7 touch it too), and `Pieces` keys, which must hold the decision to split.
- **Order:** instruction and interpreter law, stub and `team`, `Split.cs` on a loop marked free by hand, then `Apart`, price, Night Shift.
- **To measure:** `puckc run --ticks n --cores k`, which does not exist yet.

**This page ends** when its part is built; what is true then stands in `spec/`.
