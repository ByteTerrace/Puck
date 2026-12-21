# The register allocator's end state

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
  - A comparison or test of a value against an immediate leaves the value where it lives: a spilled one is compared in its slot
    (`cmp [slot],imm`, `test [slot],imm`), not reloaded first.

Measured on the Deck (processor 3; `alloc.py` in design/clock on deck-clock). Each step was timed against the step before it, on every
probe whose bytes changed.

| Step | Probes changed | Level | Faster | Slower |
|---|---|---|---|---|
| step c | none | | | |
| d, the five released | 5 | 5 | 0 | 0 |
| d, arithmetic | 150 | 144 | 4: sin −2.9, cos −2.2, p_join −3.1, r_about −1.4 | gcd64 +4.6, follow_eager0 +0.9 |
| d, comparisons | 104 | 94 | 9, by 1.0 to 3.0 | follow_eager0 +2.5 |
| d, `cmp [slot],imm` | 21 | 21 | 0 | 0 |

In the slower rows:
- gcd64's code is identical apart from a rip-relative offset, so its change is layout.
- follow_eager0 does the same instructions in another register. Its two `cmp [slot],imm` now fold, but they sit before its loop: folding
  them left it level, so they are not where its +2.5 comes from.

## Not built yet

1. **The rest of step d.** Turn each form that still declares `Emitter.Scratch` to temps, and delete its slot path in the same change.
   - x86/declared lists those forms and the scratch registers each writes.
   - Each form declares as register-only (`Demand.Inputs` and `Outputs`) only the operands with no memory form. A slot that folds into
     the instruction must stay a slot: reloading it costs (measured in step c, up to 5.8 cycles).
   - Next: Load, Store, Select, Convert and Unary, then the rest. When no form names a register of `Scratch`, `Spare.Kept` and `Scratch`
     go away.
2. **Return values hinted to rax.** Measure with the 2060's dictionary tool before and after: `mov rax,x` before `ret` was 4.9% of hot
   instructions, and preserved push/pop sat in 103 leaf functions. Then split ranges around calls and hot loops before claiming speed.
3. **A constant kept in a register across its uses.** Zorder.key2 at the upper end rebuilds a mask with `movabs r11` before each `pdep`;
   Sha256 rebuilds its pshufb mask four times a block.
4. **Rattle's other ideas:** spill-slot packing, slots 1 KiB apart (store forwarding), vzeroupper by flow, shrink-wrapped saves, and a
   small validator run after allocation (check_alloc).
5. **A cmovbe/cmova probe.** On the Deck, two independent cmovbe take 2.09 cycles a group (about one a cycle), and a whole product
   beside them adds 0.4 to 0.8. Zen 2 may want its own entry for them.
6. **The calling convention on both ends, after the allocator.** Stage 1: i32x4 and i64x4 held whole, the u64x4 forcing rule and R013
   dropped, vzeroupper moved to the thunks, PUCKIFC 14. Then stage 2.

On the Deck, x86/pure (from the tip) holds alone in 15 s but ran past its 60 s inside the parallel quick set.
