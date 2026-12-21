# Part 7: code for the processor that runs it

**Main point:** make both ends on every save, side by side. It costs nothing I could measure, and making only one breaks the page's own promise about hashes.

## 1. The path: `deposit`

| Stage | Where |
|---|---|
| Checked | `Front/Checker.Calls.cs:1023`, `DepositStep` (`Bound.cs:118`) |
| Lowered to PIR | `Lower/Lowering.cs:866` |
| Judged | `Pir/Interpreter.cs:168`, which has no end |
| Inlined once for both ends | `Products/Build.cs:264` |
| **The ends part** | `X64/Machine.cs:250` (Low runs `Deposits`), `:273` (`Folds`) |
| Emitted | `Emitter.cs:1276`; the piece's key already holds the tier (`Pieces.cs:156`) |
| Image | `Build.cs:249`; `Pkm.cs:57` writes ISA 1 |
| Plan | `Compose.cs:171`; `Plan.cs:418` refuses a second image |
| Node | `plans.puck:242` refuses one too |
| Stub | `plan.puck:48` picks the row, `pkm.puck:81` checks it, `map.puck:67` maps it |

## 2. What an author writes

Nothing, so lines before and after are equal.

```puck
// A. worlds/cells, as it stands
keys[i] = Zorder.key2(cell = (cell_at(x = motes[i].pos.x), cell_at(x = motes[i].pos.y)))
// B. 64 hands of cards, each a mask over one deck
for i in 0..count { ranks[i] = extract(deck, held[i]) }
// C. Night Shift, light.puck, as it stands
brightest = max(brightest, there)
```

| Tick, µs | Low, Zen 4 model | Upper, Zen 4 model | This PC, median |
|---|---|---|---|
| A | 1.26 | 1.20 | 4.57 → 4.80, noise |
| B | 3.05 | 0.02 | 2.29 → 0.55 |
| Night Shift | 33.81 | 33.97 | 62 → 66, noise |
| Pinball | 0.47 | 0.48 | 2.65 → 2.15, noise |

PC times include the node's work and were taken under load. After 2,000 ticks, the printed state was equal at both ends in all four worlds.

**Mistakes.** Both are refused today:
- `cpuid(...)` in a tick: `E002: Simulation cannot run this operation because it asks which processor this is`.
- `Cpu.features()` in a tick: ``E002: `Cpu.features` cannot run in `tick` ``.

Both say "Move this work outside simulation", which misleads. I would say: "Write the plain operation. Each processor gets its own code for it."

## 3. What it becomes

There are no new Bound forms or PIR. The selector expands it.

```
A, B  bits.deposit / bits.extract → Low: carry-less square, or a loop over set bits; Upper: pdep / pext
C     the same bytes today; with part 5, one loop at 8 lanes (Low) or 16 (Upper)
plan  {1, image} {2, image}, shared slots; only {1, image} where the bytes are equal
```

**A save:**
1. Check, lower and inline once.
2. Emit each function for Low. Emit it again for Upper only if its selection asked for the tier.
3. Link both side by side. Equal bytes give one image.
4. Compose one plan with both, and check the bindings of each.
5. Write the objects, then `edit`.
6. The stub maps its own end's image, or ISA 1 where there is no second.
7. Trials run the machine's own end first, then the other where the processor can.

**A release** does the same and adds no step: `Closure.cs:19` already collects every image. The selector and stub stay Low.

**The choice.** The stub reads CPUID and XCR0 once, before it maps the node. `host.cpu()`, which nobody calls today, also returns the end, and the node logs it. `--end low` can only lower the choice.

## 4. Files

| File | Change |
|---|---|
| `Tier.cs`, `Machine.cs` | The tier becomes a record of what an end may do, including lane width. Selection reports whether it asked |
| `Build.cs`, `Shelf.cs` | Two machine codes and images |
| `Compose.cs`, `Plan.cs`, `Pkm.cs` | Two rows; bindings checked for each; deepest stack of both |
| `CallRecords.cs:34` | Hash ISA 1 only, or every record goes stale |
| `MachineTrials.cs` | Both ends |
| `std/cpu.puck`; `stub/{plan,pkm,host,terminal}.puck`; `node/{plans,scheduler}.puck` | The choice, the row, the log line |
| `spec/{plan,image,abi}.md` | Text; `design/versions` goes |

## 5. How it can be wrong

| Plant | Law |
|---|---|
| Upper's `pdep` loses the mask's top bit | `x86/ends`, new: each std and world function whose bytes differ, both ends against the interpreter, with edge masks |
| The choice tests XCR0 with `6`, not `0xE6` | `stub/ends`, new: a pure choice over recorded CPUID words (this PC, Deck, i5-8400, a hypervisor hiding ZMM). Nothing is executed |
| The piece's key forgets the tier, so Upper gets Low's code | `build/one-function`, comparing both images |

`node/ends`, also new: one recording gives the same chain and state at each end, and a save made at one end goes on at the other.

## 6. What the page has wrong

1. **"Only the machine's own end on a save" contradicts "hashes do not depend on it".** `sim_plan` covers the image digests (`Plan.cs:123`), and the state hash covers `sim_plan`; the chain names the plan. A save also resumes on *its own* plan before switching (`scheduler.puck:1858`). From the code, one made here would not open on the Deck.

   Night Shift saves on this PC, one function edited, median of 12:

   | | ms |
   |---|---|
   | One end | 24.6 |
   | Both, side by side | 23.8, repeated 24.4 |
   | Both, in turn | 31.9 |

   These exclude encoding and writing the second image. Under heavy load, one took 95.7 and both 96.4. The Deck, with fewer cores, is unmeasured.

2. **The upper end gains nothing yet for Night Shift or pinball.** 14 of Night Shift's 23 module images differ, almost all only by `Folds`, for no modelled gain. I would fold at both ends until the Steam Machine shows otherwise. Then a module without deposits or lanes keeps one image.

3. **No tuning table yet.** I know of no processor with the upper bits and a slow `pdep`. Zen 3 and the i5-8400 stay Low and lose fast `pdep`.

4. **Fix the bits now, since an image cannot name them.** I would take the versions paper's list plus IFMA (leaf 7, `ebx` bit 21).

5. **"No lanes for `fixed64` products" holds only for Low.** IFMA multiplies eight 52-bit lanes exactly, where ranges prove the fit.

**Needed from others:**
- **Part 5:** lane width taken from the tier, and an interpreter that runs 8 and 16 lanes.
- **Part 6:** the same hidden exports and imports, in the same order, at both ends.

**Outstanding:** your answers on 1, 2 and 4.

**Unverified:** Deck save time, the refusal in 1, and IFMA's gain.

**Tooling surprises:**
- `puck lease` refuses to run from a directory outside a checkout.
- The model prices `pext` with an unknown mask on Zen 2 at a tenth of the loop (0.45 against 4.57 µs). `Deposits.cs` records the opposite from the Deck.
- A second `serve` on the same edits reuses kept code, so it shows no `emit` time.

**This page ends** when its part is built.
