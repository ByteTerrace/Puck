# Bake memory

A cold bake ran machines out of memory, refused work it had admitted, and threw away GPU work it had already done. The owner has made this the first priority on every machine.

The answer is one authoring pool of size-classed slots carved from the machine's free memory, a job admitted once for everything it needs through to completion, nothing admitted ever refused, and every admission reading one answer; [the residency decision](../decisions/residency.md#one-selector-passive-by-default-explicit-by-choice) describes it, from "Nothing admitted is refused" on. This plan holds the readings that judge it on each machine and the work it left open.

## What starts a bake and what can stop one

Read these decisions in order. The [system map](system-map.md#the-bakes-cpu-stages)
names the workers and storage behind them.

| Question | Decision and precedence |
|---|---|
| Which tier can a view resolve? | `SdfMeshDemand` takes the smallest pixel across views and copies in group units. The watch revisits moved boxes, changed points and crossed bands. `SdfMeshTier.Demanded` biases only through the floor. Far demand can ask for more. An offline `PlannedTier` overrides views. |
| What draws first? | `KeepingHeldTiers` preserves a standing shape across program edits. New arrivals take the floor or a coarser demand, then `StartFirsts` raises them. A stored floor with no answer leaves the miss to ordinary detail. Empty coarse meshes step toward the floor. Eviction takes the kept floor. |
| When does detail change? | `Retier` reads the attention list every eight frames. A hold precedes replacement. The grant prices finer candidates nearest first, gives back spare bytes under pressure and moves bias last. With room, the spare timer depends on when the resident tier became spare. A replacement draws its predecessor until exchange. |
| Is the work already done? | `CanonicalTier` merges equal refinements after search. `StoredRung` and `DemandRung` can substitute other stored tiers. A kept floor, library hit, leader, share, disk entry or checkpoint precedes sampling. `CountBaked` reports an arrival, first detail, finer or coarser replacement, eviction, retry or explicit ladder fill on a miss. Live inputs count separately. Ladder policy fills missing distinct tiers after landing. |
| Can a lattice start? | Owed and ordinary takes share `TakeUnderGate`. Gate contention defers a take, as do an old program, mismatched atlas or samples, bounds work and batch limits. Visibility, debt and existing admissions order the offered groups. Readback reserves a shared window. Backlog, any waiting refinement, a heavier world's recent miss and the first slot miss can each stop all starters. Sampling, refinement and contour each ask the authoring pool for room. A copy refused by play parks after storage. |
| When does it run? | Workers prefer answers and urgent finishing stages. GPU turns share the queue by view weight. The owed take precedes optional work. Both allowances shrink with frame cost. A job larger than its allowance holds the turn while credit accrues. An ordinary frame defers a contested resumed take, dress, observation and exchange, and assumes lighting still owes work. Exact frames retain their ordering. |

### Invariants to build

- Let D(p) be the clamped, biased tier at pixel p. Keep the previous **view**
  choice clamped to [D(p/√2), D(p)], starting at D(p). The watch covers both
  edges. Apply far demand and proven equivalence to that choice. Delete the
  spare timer and give back unpressed detail only for an already available
  answer. A landing never selects the next view tier.
- One bake generation owns the prepared plan and equivalence table. A reload
  replaces both together. Only a stored result, valid empty or proof of
  equality advances a ladder. Bound retries and expose a persistent gap.
- One group owner keeps its admission from the first slab through storage.
  The pool reserves the shared answer window and a path to finish. Resize
  that owner's promise as the sampled plan and crossings become known.
  A waiter holds its working set. Other jobs may use remaining room. Remove
  the global vetoes and fourfold slot rounding. Backlog controls work ahead.
- Give owed work a quarter period even over budget. After a queue drain,
  a held unit priced at C with debt B can bank its price in at most
  4(C + B) seconds of credited time. Pump gaps, worker service and device
  completion are separate. Check the oldest wait alongside the credit.

Check the warm routes by repeated identity and geometry in `bake-begun`,
then settlement at close. Separate cold dispatch from waits and worker
stages before attributing elapsed time. The readings below judge the pool.

## Open work

The owner scheduled the next round as open work. It serves the accounting bar below, which the pool does not yet meet: the native allocator holds gigabytes that no owner names at the bake's peak ([the wave's bake-memory row](wave.md#items) holds the latest reading), so the slots cannot bound what the bake holds. It is a diagnosis rather than a fourth design round:

- **Attribute every native allocation to its owner.** Find each by call site, through mimalloc's per-heap statistics or an allocation trace, and bring each into an owner or a slot.
- **The crossings stage's storage.** It sits outside both `PeakOf` and the contour door; account it and admit it through the pool.
- **The mesh store's write queue.** It has no slot; give it one, so what waits to be written is held in the account.
- **A play copy parked holds its product without a slot.** A landed mesh whose copy into the library play's room refused waits parked (`Park`) holding the mesh, with its slot given back, and nothing bounds how many wait. It is play's room that refuses, so the bound belongs with play's, in the streaming plan.
- **Size the rest of the contour's lists from its crossings.** The quad, corner and axis lists in `SdfDualContouring.ExtractRefined` start at a quad a crossing edge; the partitions' plane and hand-off lists, the merged lists and the speck pass still grow by doubling from empty, which is why a large surface holds more bytes a crossing than a small one (the estimate, `SdfSampledLattice.ContourBytesPerCrossing`, is 960 to cover the largest measured). Started at their final size, the estimate can come down toward the 520 bytes a crossing the contour names, and every finishing job reserves less.
- **Contour by chunk.** The contour's working set grows with the group's crossings, and no bound on a group's lattice bounds its crossings, so the progress slot grows to the largest finishing job and a job larger than the pool runs past it. Contouring a group in slabs of crossings, each slab's vertices and quads published before the next is built, would bound the contour's working set by the slab and make every finishing job fit a fixed slot. It must leave the mesh's bytes unchanged (vertex and quad order included), which is what makes it its own piece of work.
- **Admit the CPU audit's per-mesh tasks through the pool.** Its per-mesh audit tasks (`MeshCommand`'s `AuditAt`) run beside the bake outside the account, about 0.45 GiB above a serial run on the Steam Machine's nine-prototype set. Admitting them means metering what `SdfMeshAudit` allocates (its evaluators and sample arrays are managed and unowned) through an owner and estimating it per mesh; until then the pool's budget, read before they start, does not see them.
- **Slots as regions.** If the overrun count stays at zero across the debug world, the official world and the gallery, a slot can become a mimalloc arena (`mi_reserve_os_memory_ex` with an exclusive arena and a heap in it), and the bake's allocations then come from the slot itself.

## Readings that decide it

A cold D3D12 bake of `worlds/debug/debug.puck` into an empty `--cache-dir` on the RTX 4070, with `host.memory` at 40 s (the pre-bake baseline), mid-bake (about 110 s) and at settle, and the `[memory.pool]` line. It passes when:
- **the account sees what the bake holds:** the `native-allocator` row's residual is at most 10% of what its owners name, plus 256 MiB, mid-bake and at settle; and at the allocator's peak (`allocator-peak-split`), `allocator-unnamed` is no more than the baseline's allocator commit less what its owners named then, plus 256 MiB;
- **the bake stays in its budget:** at the private resident peak (`private-resident-peak-split`), `authoring` is no more than `authoring-budget-peak` plus the overrun bar below, and `unnamed` no more than the baseline's private resident bytes less what its owners and device blocks held then, plus 10% of the budget for the bake's managed and runtime bytes no slot names. `play` is not the bake's: it is the meshes the bake landed and what play does meanwhile, which play's own bar bounds. The whole-process peaks (`allocator-stats-committed-peak`, `private-resident-peak`) count play's growth with the bake's, so on their own they say nothing of the pool, and the split is what decides;
- **admission schedules:** play `refusals` are under 50, and `refused-by` names who was refused if not; `overrun` bytes are at most 2% of the authoring bytes held at the bake's peak, and the done line's `worst` names the stage to fix if not, with `contour-held`'s measured bytes a crossing at or under its estimate; `past-pool` is 0 on a machine whose budget holds the scene's largest finishing job, and otherwise names how far past the pool that job ran;
- **nothing admitted fails:** no `work failed` and no `readmitted` line, and `discarded` in the done line is 0;
- **the machine keeps its floor:** the OS's available memory at the readings is at least the margin (an eighth of installed memory) less the progress slot;
- **the output is unchanged:** a store entry's bytes carry the build's bake identity, so they differ between any two builds and cannot show it. `puck mesh audit --cpu` bakes each group offline through the same `SdfMeshPathBake` and prints its mesh (triangles, vertices, every level's triangles and error, its extent and region bytes); the base build's and this one's print the same for the light, Moth and physics labs and the moon (`worlds/moon/moon.puck`), compared by the MD5 of their `levels:` lines and of every group's heading;
- **the bake is no slower:** a `puck measure` cold-bake wall-time pair, the base build against this one, under the quiet lease, shows no regression past its spread.

The RTX 2060 machine repeats the cold bake and the `puck measure` pair, and the Steam Machine the official world's cold Vulkan bake with its store off tmpfs, and each passes on the same figures. The Steam Machine repeats `puck mesh audit --cpu worlds/official`, which passes when it completes and prints its summary.

---

[Plans](README.md) · [Residency decisions](../decisions/residency.md) · [Streaming and memory](streaming-and-memory.md)
