# The register allocator's end state

**This page ends when** `Emitter.Scratch` and `Spare.Kept` are removed from `bootstrap/Compiler/X64/` and the remaining calling-convention and Steam Deck probe items below are either landed or closed.

The x86 back end allocates registers by linear scan (`bootstrap/Compiler/X64/Allocator.cs`); `Emitter` emits each operation's form from
the homes it gets. The end state: the allocator owns every register and every spill, and no register is kept out of allocation for the
forms. Each form declares what it takes (`Demand`), and the laws check that the bytes take nothing more.

## What is built

- **Laws.** x86/moves (parallel moves), x86/declared (every register a span writes is declared, cold fragments too), x86/demands
  (random demands drawn per operation must hold), x86/pressure (the x86/programs programs with 1 to 3 general and 1 or 2 vector registers,
  and random register-only operands).
- **Parallel moves** (`ParallelMove`, in Emitter.cs). They break general cycles by `xchg`, and other cycles through a slot. They stage
  through `Spare` registers and borrow one into the slot when none is free: one no move names, or else one no move still to come reads,
  writes or addresses.
- **Demands** (`Demand.cs`). Registers held at the read, at the definition or at both, given as fixed intervals; temps; `Late` (an input
  read after a definition is written never shares its register); `Inputs` and `Outputs` (values a form takes only in registers).
- **Spills owned by the allocator (step c).** A spilled value that a form takes only in a register gets a register free at that point
  (`Result.Reloads`). The emitter loads it before the operation and stores it after. Where no register is free, the allocator reserves one
  at that operation and allocates again; from round 6 a reservation holds everywhere, and after 12 rounds it refuses (Rattle's search).
- **The five registers released (step d, first part).** rax, r10, r11, xmm14 and xmm15 are allocated like any other register, and are
  tried last. A form not yet turned to temps declares them clobbered (`Emitter.Scratch`). Copies, calls, returns and parameters stage
  through registers no value holds there (`Result.Free`). Where none of a class is free, the function keeps `ParkSlots` slots for
  borrowing.
- **Forms on temps (step d, so far).**
  - Plain integer arithmetic (`Emitter.Arithmetic`) and integer comparisons and branches (`Emitter.Comparison`) declare what they take.
  - Each scratch register such a form names maps to its next declared temp (`Emitter.Fresh`). Naming more than it declared throws, so
    the laws catch a short declaration.
  - A register a value lives in goes through `Emitter.Through`, never through `Fresh`.
  - A comparison or test of a value against an immediate leaves the value where it lives (`Operation.Folds`): a spilled
    one is compared in its slot (`cmp [slot],imm`, `test [slot],imm`), not reloaded first. Never a vector, which `ptest` reads only in a
    register. Zen 4 renames only a `mov` reload and pays a folded load about 6 cycles. The upper target folds all the same: by the
    estimate, reloading there makes the tick of Night Shift 33.97 µs for 33.81 and of the pinball table 0.48 for 0.47. A measurement on the
    Steam Machine can change that.
  - The k-word chains: `Carry`, `MultiplyWide` and `Accumulate` write their words in place in the registers they are given.
  - `Load`, `Store`, `Update` and `Address`; integer `Unary` (neg, abs, not, bswap, popcnt, lzcnt, tzcnt); a two-word add or subtract
    that wraps (`Emitter.Summing`); a two-word value narrowed to one (`Emitter.Narrowing`); a select of integers by a one-word
    comparison (`Emitter.Choosing`); a carry-less product, a deposit or extract, and a CRC-32C step;
    every vector form (`Emitter.Vectoring`).
- **Hints.** A carry step's word shares its input's register. A commutative operation's result is hinted to its second input too, where the
  operation folds (`Operation.Folds`): it reads a spilled first input in its slot.
- **Formulas make first the operand that needs more registers** (Sethi and Ullman's label; a tie keeps the written order), only where
  every leaf is eager.

Measured on the Deck (processor 3; `alloc.py` in design/clock on deck-clock). Each step was timed against the step before it, on every
probe whose bytes changed.

| Step | Probes changed | Level | Faster | Slower |
|---|---|---|---|---|
| step c | none | | | |
| d, the five released | 5 | 5 | 0 | 0 |
| d, arithmetic | 150 | 144 | 4: sin −2.9, cos −2.2, p_join −3.1, r_about −1.4 | gcd64 +4.6, follow_eager0 +0.9 |
| d, comparisons | 104 | 94 | 9, by 1.0 to 3.0 | follow_eager0 +2.5 |
| d, `cmp [slot],imm` | 21 | 21 | 0 | 0 |
| d, Carry, MultiplyWide, Accumulate | 47 functions | | p_join −4.5, follow_known −4.8, p_inverse −3.5, r_turn −2.4, and 4 more | follow_calm +4.5, r_join +2.4, follow_eager0 +2.2, dot3_1000000 +2.1 |
| heavier operand first | 5 functions | | follow_calm −14.0, follow_eager0 −6.2, p_join −2.0, slope −1.9 | follow_known +3.7 |
| d, Load, Store, Update, Address | 158 functions | | r_join −2.0, r_turn −1.2, way_out −0.9 | r_about +1.4 |
| d, integer Unary | 27 functions | | follow_eager0 −2.0, r_between −5.0 | none |
| second-input hint | 70 functions | | p_join −3.3, r_join −1.8, floor_modulo −1.4 | slope +1.4, times11 +1.1 (one mov fewer each: layout) |
| Sethi–Ullman label | 3 functions | | follow_eager0 −4.8, follow_known −5.0 | follow_calm +5.2 |
| d, two-word add and subtract | 45 functions | | dot3_1000000 −2.3, r_join −1.9, p_join −1.9, crossed −1.8 | follow_eager0 +3.7 |
| d, two words narrowed to one | 19 functions | | follow_calm −2.9, third4 −2.5, way_in −1.4, way_out −1.2, prod_tenth −1.2 | none |
| d, integer Select | 36 functions | | lim1000 −1.5, lim1000000 −1.2, dot3_1000 −0.9 | next3 +1.2 |
| return values hinted | 13 functions | | follow_eager0 −9.4, follow_calm −3.1, value3 −2.5, r_about −2.3, slope −1.1 | p_join +5.3, r_join +1.1, sincos_half +0.9 |
| d, carry-less product, deposit, extract, CRC-32C | 4 functions | 4 | none (key2 +0.8) | none |
| d, every vector form | 3 functions | | slope3 −5.0, value3 −3.4 | hash2_four +1.5 (10 instructions fewer) |

From the k-word rows on, all 228 probes of steam-tip were timed for each step, and the "Probes changed" column counts changed functions.
`t_follow` is not in the table and judges no step: it takes about 273 or about 288 cycles, and the code of `follow` and the rest of the image
decide together which. At the narrowing step the old `follow` in the new image takes 291, the new one in the old image 287, and no single
region of the change put back moves it (deck-clock, `design/clock/kword/moved.py`). The other follow probes swing both ways too, by less.
A select's result is not hinted to its choices: that saves 7 instructions in 16 functions and makes `crossed` 2.4 slower, by what is spilled.

The Steam Machine (Zen 4, upper end, 40 rounds, one layout) timed the narrowing step, 8f7fed1d7b against ed66fe7c04, in cycles a call; its
outputs come on steam-clock-zen4:

| Better | Worse |
|---|---|
| follow_calm −5.1, follow −5.0, follow_eager0 −3.2, follow_known −2.9, muladd −1.4, dot −1.0, times11 −0.8 | way_in +1.9, way_out +1.9, h_turn +1.1, h_join +1.0, cross3 and kcross3 +0.9 (on the line of what the clock can tell) |

Eleven others are level. way_in and way_out gain on the Deck and lose there; whether the order of their moves explains it is open.

In the slower rows:
- p_join's +5.3 at the return hint takes two functions: with Rotations.compose alone from the new image it is 1.9 slower, with
  Rotations.hamilton alone 0.4, with both 5.6 (deck-clock, `design/clock/kword/given.py`). Neither spills more nor is longer.
- gcd64's code is identical apart from a rip-relative offset, so its change is layout.
- follow_eager0 does the same instructions in another register. Its two `cmp [slot],imm` now fold, but they sit before its loop: folding
  them left it level, so they are not where its +2.5 comes from.

## Not built yet

1. **The rest of step d.** Turn each form that still declares `Emitter.Scratch` to temps, and delete its slot path in the same change.
   - x86/declared lists those forms and the scratch registers each writes.
   - Each form declares as register-only (`Demand.Inputs` and `Outputs`) only the operands with no memory form. A slot that folds into
     the instruction must stay a slot: reloading it costs (measured in step c, up to 5.8 cycles).
   - Next: the one-word forms of `Convert`, a select of float32 or by a wide or float32 comparison, the saturating two-word sums, two-word
     multiply, min, max and shifts, then the rest. When no form names a register of `Scratch`, `Spare.Kept` and `Scratch` go away.
2. **Copies at the exit, done.** A returned value is hinted to its return register. Over the node, the stub, the worlds and std's recorded
   functions (deck-clock, `design/clock/heat`), a copy into rax at the exit went from 5.2% to 2.3% of the instructions that run, and to 0.2%
   once a carry-less product left rax alone. Passing the hint on to the values a result is computed from in place took 31 more instructions
   out of the node, none where code runs, and made slope 3.8 slower. Next, split ranges around calls and hot loops before claiming speed.
3. **Not a wide constant kept across an innermost loop.** It was built and taken out: 6 of the same 974 functions change, none that the
   records show running, and Pond.tick and Drift.tick grow. Only the probes gained (dot3_1000000 −3.1, next3 −4.3, lim1000000 −1.4).
4. **Rattle's other ideas:** spill-slot packing, slots 1 KiB apart (store forwarding), vzeroupper by flow, shrink-wrapped saves, and a
   small validator run after allocation (check_alloc).
5. **A cmovbe/cmova probe.** On the Deck, two independent cmovbe take 2.09 cycles a group (about one a cycle), and a whole product
   beside them adds 0.4 to 0.8. Zen 2 may want its own entry for them.
6. **Probes the price model asks of the Deck:**
   - P2: Rotations.compose then Rotations.rotate_vector back to back on independent inputs, as Transforms.compose calls them. The model overlaps the two calls
     by about 13 cycles, the Deck by about 1. No buffer of the core explains it: with 112 or 160 in the reorder buffer, 60 to 140 renames
     or queues 8 to 14 deep, Transforms.compose comes to at most 156 of the Deck's 162, and what brings it there prices other functions dearer.
   - P3, if P2 leaves Rotations.compose short: its two halves, the Hamilton product and the normalization (rotations.puck lines 55 and 56).
7. **The calling convention on both ends, after the allocator.** Stage 1: i32x4 and i64x4 held whole, the u64x4 forcing rule and R013
   dropped, vzeroupper moved to the thunks, PUCKIFC 14. Then stage 2.

On the Deck, x86/pure (from the tip) holds alone in 15 s but ran past its 60 s inside the parallel quick set.
