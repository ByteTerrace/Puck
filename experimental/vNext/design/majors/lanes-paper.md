# Lanes: the paper

By the Deck, 12-21. Counted on 15df6c6aec with a probe that walks the PIR of std, the node and Night Shift; the pinball table read on b300253276.

## 1. The path of a loop

`for i in 0..n` is bound in `Checker.Statements.cs:625` (`For`) and stands as `Repeat` (`Bound.cs:212`). `Lowering` makes a PIR loop of it: a constant range keeps
its index (`loop %k bound 37`); a count known only at run time becomes `if 0 < n { loop carry(%i) { ... next %i+1 while %i+1 < n } }`. `WorkedOut` and `Inliner` run over the
linked module. Then each function goes through `Selector.Passes` (`Machine.cs:238`): Divisible, Carried, Unroll, Exits, Deposits, Values, Height, Lanes. `Values.cs:713` turns `index`
into pointers that step. `Machine.cs:1014` lays the loop out, `Packed.cs:241` selects vectors, `Machine.cs:169` gives a vector two or four slots, `Emitter.cs:1024` writes it, and `Cost.cs` prices
the machine code. The interpreter runs the module as it was before `Passes`, and `Laws/Passes.cs:18` runs it again after each one.

**The new pass, `Abreast`, stands after Exits and before Deposits**: short inner loops are unrolled by then, so the light's four directions are straight code, and Values can still clean
what it makes. `Lanes.cs` keeps its name and its work (four adjacent accesses).

## 2. What an author writes

Nothing new, so there is no message. `puckc ask --code` says above a loop how many steps it takes at once, or the line that keeps it from that.

## 3. What it becomes

**A. The light** (`Light.spread`, 21 rows of 37 tiles; its block is 979 ns of Night Shift's 101,628). The inner step, with the four directions unrolled:

```
loop %x bound 32 by 32 {                       # u8x32, then the rest of the row as it is now
  %own  = load u8x32, %glow + %x
  %l    = load u8x32, %glow + %x - 1           # the first and last tile of a row stay scalar: their `else 0` differs
  %b    = max (max %own, %l), (max %r, (max %up, %down))
  %n    = sub.sat %b, 1
  %w    = ne (load u8x32, %walls + %x), 0
  store (select %w, 0, %n), %next + %x
}
```
About 12 operations for 32 tiles, where a tile takes about 13 cycles now. I expect a fifth of the time or less, which is under 1 % of the tick.

**B. Rank sort** (`Sorts.rank`, up to 82 keys, the inner loop over earlier keys). Free but for the sum `later`; `places` is its own buffer:

```
%c = gt (load u64x4, %keys + 8j), %key4        # unsigned: both sides with the top bit turned, then vpcmpgtq
%o = narrow u32x4 of %c as 0 or 1
store (load u32x4, %places + 4j) + %o ; %later4 = %later4 + %o
```
Four pairs in about 8 operations against 4 × 5. I expect a gain from some 12 keys up.

**C. Two equal keys side by side** (`Crowds.build`, `keys[k] == keys[k-1]`), the same shape as `Bytes.equal`, `Bytes.blank` and `order`: a search that leaves early and writes nothing.
Four compares, one `vptest`, and at a hit the scalar loop starts again at that block, so it finds the same first step. Reading ahead is right only because the loop's own count
bounds every index; where `n` itself changes in the loop, there is no block.

**What will not win, and why** (of the inner loops counted, 140 call something and 20 have at most three turns):
- **The time of Night Shift.** `Flocks.divided` 38 %, `Flocks.evaluate` 14 %, the wide division 6 %: products of 128 bits, no lanes. `Neighborhoods.query` 28 %: each step hangs on the last.
  Lanes save about 1 % there. *Cores* win there: the outer loop of `Moths.steer` writes only `next[i]` and reads `own`.
- **Structs in a row.** `most = max(most, balls[i].radius)`, 40 bytes apart: a load and an insert per lane is what the scalar loop does already, and four of them wait on the loads, not on the maximum. A gather is
  microcode on Zen 2. I will measure it once and write down what columns would give.
- **The pinball table.** The step of its obstacles is `Cushions.travel`: a box test, then a search that calls. Its first two lines alone are free. The win is to ask the box test of all rails in
  lanes and call only for those that pass. That splits a loop in two: a later step, and the exact disc against a segment comes first.
- Histograms (`Sorts.scatter`), hashes, carries between words (`P384`).

## 4. `Lower/Apart.cs`, for `two-worlds` too

```csharp
public abstract record Apart {
    /// Each step touches memory that no other step writes. Sums are the carried values that only gather, in any order.
    public sealed record Free(IReadOnlyList<Gathered> Sums, IReadOnlyList<Meeting> Unless) : Apart;
    public sealed record Not(Instr Because, string Why) : Apart;          // `Because.Mark` is the line
}
public sealed record Gathered(int Carry, Arith Op);                        // Add (wrapping or exact), Min, Max, And, Or, Xor
public sealed record Meeting(Value A, Value B, long Step, long Bytes);     // free if these two buffers do not overlap: asked at run time
public static Apart Of(Module m, Function f, Loop l);
```
An access is `base + step × i + offset, bytes`. Two accesses are apart when their bases differ for certain (two `stack` buffers, a buffer and a parameter), or the base is one and the steps' spans
do not cross. Calls: *cores* needs them, lanes do not; so a function has a summary (reads through these parameters, writes through those), and an
unknown call is `Not`. **An early leave is `Not` for cores**; lanes take case C by themselves. An exact sum may not overflow on the way: a partial sum of a different order can. Lanes add
wrapping, which ends in the same bits; the claim that no partial sum overflows holds for the scalar loop only and is not carried over.

**Faults:** a step that can fault is `Not`, unless its condition does not depend on the step.

## 5. Files

New: `Lower/Apart.cs`, `Lower/Abreast.cs`, `Laws/AbreastLaws.cs`. Shared: `Pir/Model.cs`, `Verifier.cs`, `Interpreter.cs`, `Parser.cs` (vectors of 8, 16 and 32 lanes that only a pass makes,
`eq`/`gt` that give a mask, `select` by lanes); `X64/Packed.cs`, `Assembler.cs`, `Emitter.cs` (more kinds and AVX2 forms), `Zen2.cs`, `Zen4.cs` (their times); `Machine.cs` (one line in `Passes`);
`spec/pir.md`. With `both-ends`: width is a number that `Tier` gives, 32 bytes or 64. `Abreast` never names a register.

**The price.** A pass cannot ask `Cost.cs`, which reads machine code. So `Abreast` decides by a small count of operations, as `Unroll.cs:15` does, and a law holds that count: each loop
of std and the worlds that was turned is compiled both ways, and may not be dearer by `Cost.cs` at its usual count, or at one turn by more than its set-up.

## 6. How it can be wrong

| Planted | Caught by |
|---|---|
| `Apart` takes a span one element too short: `a[i] = a[i - 1]` passes as free | fixed programs with distances 0 to 9 and lengths 0 to 70, run by the interpreter before and after |
| The check of two views at run time is off by one byte | the same programs over two views of one buffer at every shift |
| An unsigned compare without turning the top bit | values at 0, 1, 2^31, 2^63 and the greatest in each lane |

And drawn programs: random bodies of the shapes above, each run before and after the pass, with the rest at every length modulo the width.

## 7. What the page has wrong

1. **"Two fields of state do not overlap" is true and does not reach far.** `lang.md:800`: two views may overlap, and writes are seen in order. In PIR both are a `ptr`. So
   loops over views need the question at run time (`Unless`), or fact (3) that parameters are apart. **I want that fact kept in the interface; for (3).**
2. **The checker's proofs do not reach PIR as facts about a loop**, only as `prove` on single values. That is enough for lanes: indices are recovered from the steps.
3. **Night Shift will not show lanes.** Measure by the light, `Sorts`, `Bytes` and `Views`, not by its tick. If the hour is short, *cores* has the larger win, so `Apart` comes first:
   I hand that over alone, with its laws, before `Abreast`.
4. **"Eight u32, four u64" leaves out the best case.** Bytes are 32 at once, and tiles and grids are bytes.

**This page ends** when its part is built; what is true then stands in `spec/`.
