# Bake memory

A cold bake ran machines out of memory, refused work it had admitted, and threw away GPU work it had already done. The owner has made this the first priority on every machine.

The [residency decision](../decisions/residency.md#one-selector-passive-by-default-explicit-by-choice)
defines the view band and the authoring pool. This plan maps the decisions
to the code and keeps the measurements that judge them.

## What starts a bake and what can stop one

Read these decisions in order. The [system map](system-map.md#the-bakes-cpu-stages)
names the workers and storage behind them.

| Question | Decision and precedence |
|---|---|
| Which tier can a view resolve? | `SdfMeshDemand` takes the smallest pixel across views and copies in group units. The watch revisits moved boxes, changed points and crossed bands. `SdfMeshTier.Demanded` biases only through the floor. Far demand can ask for more. An offline `PlannedTier` overrides views. |
| What draws first? | `KeepingHeldTiers` preserves a standing shape across program edits. New arrivals take the floor or a coarser demand, then `StartFirsts` raises them. A stored floor with no answer leaves the miss to ordinary detail. Empty coarse meshes step toward the floor. Eviction takes the kept floor. |
| When does detail change? | `Retier` visits the attention list every eight frames. `ViewTier` clamps the last view choice between D(p/√2) and D(p). After the hold, the grant prices finer candidates nearest first. With room, only an unseen group returning to a kept floor gives detail back. Under pressure the largest savings go first, then bias rises. The old draw stays until exchange. |
| Is the work already done? | `BakeGeneration` binds the prepared plan and equal rungs to the bake inputs. After search, `CanonicalTier` merges equal refinements. `StoredRung` finds an arrival and `DemandRung` a replacement. A kept floor, library hit, leader, share, disk entry or checkpoint precedes sampling. Ladder policy fills missing distinct tiers after landing. Only `Ladder.Advance` moves its cursor. |
| Why did sampling start? | `CountBaked` reports an arrival, first detail, finer or coarser replacement, eviction, retry or fill on a miss. A failed store read adds `load-missed`. Live inputs count separately. A start that finds an equal rung after search loads that rung. |
| Can a lattice start? | Both takes read `TakeUnderGate`. A contested gate, old program, mismatched atlas or samples, bounds work and batch limits can defer it. Visibility, debt and existing admissions order the offers. The readback window precedes every first slab. Backlog limits the lead over the workers. `MemoryAccount.TakeSlotLocked` checks the bytes. A waiting continuation keeps its inputs and yields the worker. Other groups can pass. Play can park the published copy after storage. |
| When does it run? | Workers prefer answers and urgent finishing stages. GPU turns share the queue by view weight. Each budgeted step tries owed work first. Optional work follows the frame. A held owed unit drains the queue and banks its price. On an ordinary frame a contested resumed take, dress, observation or exchange defers. Lighting assumes a contested read still owes meshes. Exact frames retain their ordering. |

### Read the two loops and the cold wall

Match each `bake-begun` on the second loop with a first-loop
`bake-ended` by identity, geometry and tier. Count matches with a
`Ready` or `Empty` result, then check mesh and lighting debt at close.
A chapter's background jobs include work started earlier.

The cold bake's `wall` divides its elapsed seconds by the first applicable
state. `flying` covers a lattice in flight including host handling.
`ready` means a lattice other than an unadmitted first slab is offered.
`first` means only first slabs await admission. `working` covers CPU
stages, loads and continuations with no offer. `other` covers the gaps.
Compare `dispatch-gpu` with `flying` and inspect the oldest `waits` and
worker stages in the largest interval. Worker seconds and individual
admission waits overlap. Summing them overstates elapsed time.
The CPU audit drains the same report before exit. Its field evaluator
answers the requests on the host, so use it for counts and mesh prints.

## Open work

The [wave](wave.md#items) records the gap between the native allocator's
commit and the bytes its owners name. Check that gap again with payload
buffers and temporary encoding planes charged to the bake.

- **Attribute native allocations to their owners.** `MemoryPeakSplit.AllocatorUnnamed` subtracts named bytes from allocator commit. That gap includes pages the allocator still holds after a free. At the same peak, compare a trace of live allocations by call site with the owners. Charge any missing live storage and account separately for retained pages.
- **Crossing keys and collapse scratch.** `PlanSurfaceRows` counts the crossing and gradient rows before `AwaitContourRoom` reserves their storage. Compare the remaining `worst` overrun with the peak of the key lists that produce those counts and the scratch for simplification. Bound the growth at its source.
- **A play copy parked holds its product without a slot.** A landed mesh whose copy into the library play's room refused waits parked (`Park`) holding the mesh, with its slot given back, and nothing bounds how many wait. It is play's room that refuses, so the bound belongs with play's, in the streaming plan.
- **Size the rest of the contour's lists from its crossings.** The quad, corner and axis lists in `SdfDualContouring.ExtractRefined` start at a quad a crossing edge; the partitions' plane and hand-off lists, the merged lists and the speck pass still grow by doubling from empty, which is why a large surface holds more bytes a crossing than a small one (the estimate, `SdfSampledLattice.ContourBytesPerCrossing`, is 960 to cover the largest measured). Started at their final size, the estimate can come down toward the 520 bytes a crossing the contour names, and every finishing job reserves less.
- **Contour by chunk.** The contour's working set grows with the group's crossings, and no bound on a group's lattice bounds its crossings, so the last runnable job can still exceed the pool. Contouring a group in slabs of crossings, each slab's vertices and quads published before the next is built, would bound the contour's working set by the slab and make every finishing job fit a fixed slot. It must leave the mesh's bytes unchanged (vertex and quad order included), which is what makes it its own piece of work.
- **Admit the CPU audit's per-mesh tasks through the pool.** Its per-mesh audit tasks (`MeshCommand`'s `AuditAt`) run beside the bake outside the account, about 0.45 GiB above a serial run on the Steam Machine's nine-prototype set. Admitting them means metering what `SdfMeshAudit` allocates (its evaluators and sample arrays are managed and unowned) through an owner and estimating it per mesh; until then the pool's budget, read before they start, does not see them.
- **Slots as regions.** If the overrun count stays at zero across the debug world, the official world and the gallery, a slot can become a mimalloc arena (`mi_reserve_os_memory_ex` with an exclusive arena and a heap in it), and the bake's allocations then come from the slot itself.

## Readings that decide it

A cold D3D12 bake of `worlds/debug/debug.puck` into an empty `--cache-dir` on the RTX 4070, with `host.memory` at 40 s (the pre-bake baseline), mid-bake (about 110 s) and at settle, and the `[memory.pool]` line. It passes when:
- **the account sees what the bake holds:** the `native-allocator` row's residual is at most 10% of what its owners name, plus 256 MiB, mid-bake and at settle; and at the allocator's peak (`allocator-peak-split`), `allocator-unnamed` is no more than the baseline's allocator commit less what its owners named then, plus 256 MiB;
- **the bake stays in its budget:** at the private resident peak (`private-resident-peak-split`), `authoring` is no more than `authoring-budget-peak` plus the overrun bar below, and `unnamed` no more than the baseline's private resident bytes less what its owners and device blocks held then, plus 10% of the budget for the bake's managed and runtime bytes no slot names. `play` is not the bake's: it is the meshes the bake landed and what play does meanwhile, which play's own bar bounds. The whole-process peaks (`allocator-stats-committed-peak`, `private-resident-peak`) count play's growth with the bake's, so on their own they say nothing of the pool, and the split is what decides;
- **admission schedules:** play `refusals` are under 50, and `refused-by` names who was refused if not; `overrun` bytes are at most 2% of the authoring bytes held at the bake's peak, and the done line's `worst` names the stage to fix if not, with `contour-held`'s measured bytes a crossing at or under its estimate; `past-pool` is 0 on a machine whose budget holds the scene's largest finishing job, and otherwise names how far past the pool that job ran;
- **nothing admitted fails:** no `work failed` and no `readmitted` line, and `discarded` in the done line is 0;
- **the machine keeps its floor:** the OS's available memory at the readings is at least the margin (an eighth of installed memory) less the 1 GiB finishing reserve;
- **the output is unchanged:** a store entry's bytes carry the build's bake identity, so they differ between any two builds and cannot show it. `puck mesh audit --cpu` bakes each group offline through the same `SdfMeshPathBake` and prints its mesh (triangles, vertices, every level's triangles and error, its extent and region bytes); the base build's and this one's print the same for the light, humanoid and physics labs and the moon (`worlds/moon/moon.puck`), compared by the MD5 of their `levels:` lines and of every group's heading;
- **the bake is no slower:** a `puck measure` cold-bake wall-time pair, the base build against this one, under the quiet lease, shows no regression past its spread.

The RTX 2060 machine repeats the cold bake and the `puck measure` pair, and the Steam Machine the official world's cold Vulkan bake with its store off tmpfs, and each passes on the same figures. The Steam Machine repeats `puck mesh audit --cpu worlds/official`, which passes when it completes and prints its summary.

---

[Plans](README.md) · [Residency decisions](../decisions/residency.md) · [Streaming and memory](streaming-and-memory.md)
