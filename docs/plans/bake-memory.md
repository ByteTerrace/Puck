# Bake memory

A cold bake runs machines out of memory, refuses work it has admitted, and throws away GPU work it already did. The owner has made this the first priority on every machine. It gets one engineered fix, built from the diagnosis below, under one owner on the lead machine. Partner lanes change no memory admission code until this design lands.

## What was measured

**RTX 4070 machine** (31 GB), a windowed D3D12 cold bake of `worlds/debug/debug.puck` into an empty store, with the machine otherwise clear. Readings are `host.memory` at three points:

| | 43 s, before the bake starts | 118 s, mid-bake | 179 s, bake settled |
|---|---|---|---|
| Working set | 10.4 GB | 14.8 GB (peak 16.0) | 13.9 GB (peak 16.9) |
| Our private resident memory | 2.7 GB | 7.2 GB | 6.2 GB (peak 9.5) |
| Account: live / held / peak | 0.13 / 0.30 / 0.34 GB | 2.47 / 1.10 / 4.19 GB | 1.26 / 1.80 / 5.06 GB |
| Private memory the account can't see (`private-beyond-held`) | 2.5 GB | 4.6 GB | 4.6 GB |
| Native allocator: committed / peak | 0.15 / 0.15 GB | 4.09 / 5.49 GB | 2.79 / 6.49 GB |
| Managed heap: committed / named | 1.94 GB / 0 | 1.76 GB / 0.4 MB | 1.74 GB / 0.7 MB |
| NVIDIA's DirectX shader cache, mapped (`host.mapped`) | 8.13 GB | 8.19 GB | 8.19 GB |
| Refusals / forced jobs | 0 / 0 | 2,401 / 1,599 | 3,761 / 2,345 |
| OS available memory | 18.3 GB at boot | 5.3 GB | |

The bake had no `work failed` lines and 11 `readmitted` lines, and finished in about three minutes. The full `host.memory` lines are in the commit that adds this page.

**RTX 2060 machine** (6 GB of VRAM), a cold bake of the debug world:
- 94 `work failed` lines, each a `HostMemoryRefusedException` in `FinalLattice.Values` → `OwnedBuffer.Grow` (49 KB or 186 KB), inside `Decode`/`Complete` from `SdfMeshBakeGpuWork.Read`;
- each catch calls `Abandon(batch, sampled: true)`, so GPU work already sampled is thrown away;
- host pool `refusals=5409`, `play-refused:3408`;
- `host.mapped` was 0.55 GB, a small driver cache.

**Steam Machine** (Linux, RADV): the official world's whole-world CPU audit was once killed by earlyoom. Freed workspace stayed in glibc's arenas until the CLI installed mimalloc. Its audit peak reached admission only as a fixed fallback (`HostLoadThresholds.DefaultPeakGb`), because a hold never teaches `HostStartTracker` a learned window.

## What the measurements say

1. **The driver's shader cache is mapped whole when the device opens.** It is 8 GB resident here before any bake work, and its size follows the cache's accumulated size, not this run's compiles. It is memory the process does not own and cannot refuse, so it can only be read from the OS's available memory, and every budget has to start from that.
2. **The account sees about half of what the bake holds.** At its peak the bake's private resident memory was 9.5 GB against an account peak of 5.06 GB. Three things make up the difference:
   - the native allocator's committed pages beyond what its owners hold (up to 1.5 GB of slack, freed pages not yet returned);
   - a 1.7 GB managed heap with almost nothing named;
   - runtime and driver private memory of about 0.7–1.0 GB.
3. **Admission thrashes instead of scheduling.** In one three-minute bake there were 3,761 refusals and 2,345 forced jobs. Work asks, is refused, and is forced through, so the account's answer is neither a budget the bake plans to nor a limit it keeps.
4. **Admitted work can still be refused.** On the RTX 2060, a job admitted before its GPU submit asks for its decode memory after the GPU work is done, and a refusal there discards the work. Admission does not reserve what an admitted job needs to finish.
5. **Other admissions are blind to the same memory.** The CLI's start admission (`HostProbe`) reads private resident bytes only, and an audit's peak reaches admission only as a fixed fallback.

## Questions the design answers

- What is the one budget a bake plans to, starting from the OS's available memory less a margin, with the memory the process cannot refuse (driver caches, mapped files, code) taken first?
- How does every byte the bake holds reach the account, so that live plus slack equals what the process holds within a stated tolerance? This covers the native allocator's slack and the managed heap.
- How is a job admitted once for everything it needs through to completion, decode included, so that nothing past admission can be refused and no GPU work is discarded? What does a job do when it cannot be admitted: wait, or step to a cheaper tier, with no force path?
- How do the CLI's start admission and the audit read the same answer?
- What does the bake degrade to when the machine has less memory than the scene wants, and how does it say so?

## Why it happens, read from the code

- **The RTX 2060's lost work.** A group's admission reserved `AdmissionPeakOf` (its final lattice's samples and plan) as an absolute peak, but the group's owner already held bytes from earlier stages, so the promise left (`MemoryAccount.Owner`'s `Promise`, the peak less what it holds) was short of the lattice. A readmitted group made it shorter: `Readmit` emptied `Points`, `CreaseTolerances` and `PointMaterials` with `Resize(0)`, which keeps their capacity charged. The final lattice's `Values` and `Materials` were allocated lazily, by the first slab's decode on the GPU reader thread, so that allocation ran past the promise and `TryAcquire` refused it at the machine's floor. The refused sizes (49,140 and 185,900 bytes) are final-lattice shapes. The reader's catch abandoned the whole batch as sampled, and the group, still admitted with the same slab, was dispatched again and refused again. The stage catch that calls `Readmit` never sees a decode, so nothing ever changed.
- **The RTX 4070's thrash.** Admission came in two parts: a small one at the take, and the refinement's at a second door (`Refinement`) once the plan was known. Each part could be refused, and each refusal had a force path: up to four groups a bake admitted as forced jobs, and the refinement door's own forced job. So a group asked, was refused and was forced through at both doors, and a forced step handed the allowance on through a passed total with a cap. The 3,761 refusals and 2,345 forced jobs are those two doors answering every take.
- **The Steam Machine's audit.** A hold (a heavy verb under `WorldAdmission.HoldHeavy`) is followed by `HostStartTracker` while it runs, but dropped without a recorded observation when it ends, so an offline bake's profile never leaves its fixed fallback.

## The design

### The invariant and its door

**Nothing admitted is refused.** A reservation is the only place memory refuses work, and a refused job holds nothing and waits. Once work is admitted, every allocation it makes is granted, whatever the room says.

- **The door:** `MemoryAccount.Owner.TryAcquire`, which every metered allocation reaches (`OwnedBuffer`, `RentedScope`, `OwnedLongMap`, `AllocateArray` all charge through `IAllocationObserver.Acquire`). For an owner of the authoring allowance it never returns false. A charge past the owner's reservation is an estimate error: it is granted and counted (`MemoryAdmissionReading.Overrun`, the bytes charged past reservations over the account's life), so it shows in `host.memory` and is fixed in the estimate, not refused in the work.
- **So:** a `HostMemoryRefusedException` can no longer come from authoring storage, which makes `Readmit`, `PeakFloor` and the reader's refused decode unreachable. They are deleted.
- **Where it stops:** play storage that gives way still refuses: a cache, elastic storage past the play bar, a store read's workspace. Those callers do without, or wait, as they did. They are not admitted jobs. A bake's copy into the library is play storage, and it waits parked for room (`Park`), as before.
- **A second door, for the answer path:** an admitted group's GPU answers never allocate. The take allocates the final lattice's samples (`FinalLattice.Allocate`) right after its reservation, before the slab is submitted. `Values` and `Materials` then read that storage and never grow it, so the reader thread does no allocation at all.

### The budget

The bake plans to one figure: the account's authoring room.

- **The formula:** the OS's admissible memory (free physical memory, no more than what is left of the commit limit, `HostMemory.AdmissibleBytes`), plus what the account's owners held when it was read, less the margin (`MemoryAccount.AuthoringMargin`: an eighth of installed memory, at least the headroom), less what every owner holds and has promised now. While the system signals low memory (`HostMemory.LowMemorySignaled`), the room is zero.
- **Memory the process cannot refuse comes out first, by construction.** The driver's shader cache mapped whole, mapped files, images, code, the runtime's heaps, the collector's heap and the allocator's slack are all resident before the reading. The OS's free memory already leaves them out. The account credits back only what its own owners hold, since only that comes back when they finish, so no unrefusable byte is ever planned as room. On the RTX 4070 the 8 GB cache is gone from the 18.3 GB the machine has free at boot before any group asks.
- **The walk** (`HostMemory.WalkProcess`, from the mapped-memory change) names those bytes in `host.memory`'s `mapped` and `runtime-and-driver` rows. It is what explains the room, not what computes it: the walk costs a system call per region, and the OS's figure costs one call.
- **Deleted:** `AuthoringFloor` and the authoring working set (`AuthoringWorkingSet`), a second, lower floor that let authoring take a bounded set past the margin. Progress no longer needs a second floor (see "When a job cannot be admitted"). There is one margin.

### Accounting

- **What the account holds is what the process holds.** The account's held bytes are its owners' charges. Beside them it samples the process's own bytes (`HostMemory.HeldBytes`, the private resident pages and the sections it maps) every quarter second, off the frame's thread (`ReadBeyond`). The difference, `private-beyond-held`, is now read in every process, not only under a host bar.
  - So `held + private-beyond-held = HeldBytes` at each sample, exactly, and drifts between samples by at most one `AvailableInterval` (a quarter second) of growth.
  - The physical rows (`native-allocator`, `managed`, `runtime-and-driver`, `mapped`) name where those bytes lie, and add up to private resident by construction.
  - That drift is the tolerance. Admission never depends on the unnamed part being named, because the OS's figure counts it.
- **The allocator's slack is returned promptly, not measured around.** Freed workspace sits in the freeing thread's mimalloc heap until that thread returns it. A bake worker now returns its thread's freed pages as each stage ends (`MemoryAccount.ReturnThreadMemory`, the existing door, at most every half second a thread), and a GPU reader returns them as each batch's answers end. Before, this happened only when a worker went idle (`WaitIdle`), and a saturated pool never goes idle. On the RTX 4070 that left up to 1.5 GB of `native-allocator` residual mid-bake.
- **The managed heap** (1.7 GB, almost none of it named) is the World's own managed state, not the bake's. It stays a measured row (`managed`). The room already counts it, and naming it would add an owner for every subsystem without changing an admission.

### Admission: once, for the job's whole life

- **One reservation, before the GPU submit.** A group is admitted at the take that dispatches its final lattice's first slab, for everything through to its landing: what it holds already, plus the larger of the slab-sampling peak (`AdmissionPeakOf`) and its whole bake (`PeakOf`).
  - `PeakOf` counts its fine samples by the bound its lattice and factor allow (`SdfSampledLattice.FineSampleBound`, at most four million samples), which is known before any sample is taken.
  - When the last slab lands and the refinement is planned, the reservation narrows to the planned count. A narrowing is always granted. There is no second door, so the refinement queue (`Refinement`), its forced job and its pass rules are deleted.
- **A bake's readback window** (`ReadbackBytes`) is reserved before any group is admitted, as before, by the same rules, minus the force.
- **When the head cannot be admitted, it waits.** A group refused at the take holds nothing but its lattice's description. It stays at the head (no group behind it is admitted first), and the take asks for it again only once the account's room epoch has moved (`MemoryAccount.RoomEpoch`). So a wait costs one ask per change of room, not one per take.
  - A refused authoring reservation is counted as a wait (`MemoryAdmissionReading.AuthoringWaits`), not a refusal: nothing is done without.
  - The bake's own line counts deferrals and the seconds the deferred groups waited.
- **When nothing could free room, the head runs alone.** If no group of any bake in the process holds an admission (`SdfMeshPathBake.AdmissionsHeld` is zero), waiting cannot make room. So the head is admitted alone: past the room, counted (`MemoryAdmissionReading.Alone`) and reported once per group (`[sdf.mesh-bake] admitted alone`).
  - This is the only admission past the room. It replaces the forced job, the forced allowance, its passed and finishing totals and the progress allowance, which are all deleted.
  - A heavier residency's bake wanting room (`HeavierWantsRoom`, `WantsRoom`) still holds a lighter bake back, here as before.
  - A store read's workspace (`Owner.TryReserveWithin`) is admitted alone on the same rule, read inside the account: no other owner holds a promise in the host pool.
- **Refusals become a schedule.** Admission is one ask per group, a wait at the head, and a single run alone when the process holds nothing. The 4070's thousands of refusals and forced jobs become a count of waits and a handful of alone admissions.

### One answer for every admission

- **The margin.** `HostLoadThresholds`' pressure floor (`PressureRamGb`) is the account's margin (`MemoryAccount.AuthoringMarginOf`), not a separate eighth of the machine. The CLI's start admission and a process's own admissions leave the machine the same free memory.
- **What a process holds.** `HostProbe` reads each start and each hold by `HostMemory.HeldBytes`, the figure the account samples, in place of the private working set alone. A driver whose host views are sections (one of the readings on the 4070) no longer hides them from the next start's admission.
- **What an audit reaches.** A hold teaches `HostStartTracker` its peak as a start does: each reading records a live hold's tree as an observation of its profile, and a hold that ends records its last peaks. An offline bake's admission then uses a learned window, not `HostLoadThresholds.DefaultPeakGb`.
- **The CPU audit** (`MeshCpuBake`) runs the same `SdfMeshPathBake` on `MemoryAccount.Shared`, so its groups are admitted by the same door and rules as a World's.

### Degrading

- **What the bake does with less memory than the scene wants:** it bakes fewer groups at once, never different groups. Concurrency falls to what the room holds, and at the bottom to one group alone.
- **The output does not change with memory.** No tier is stepped down for memory's sake, because a tier chosen by memory would make a mesh's bytes depend on the machine and on admission order. A mesh's bytes depend only on its group's plan, lattice and samples, none of which reads the account.
- **How it says so:**
  - each group admitted alone prints `[sdf.mesh-bake] admitted alone` with its peak and the room;
  - the done line counts `alone`, `deferred` and the admission wait;
  - `host.memory` carries `alone`, `authoring-waits` and `overrun`.
  - A machine that pages under one group alone is short of the scene's largest group. That is the floor the scene sets, and the alone line names the group and its peak.

### Determinism

A bake's output must not depend on admission order or the machine's memory.
- Admission decides only when a group runs, never what it computes.
- The deleted `Readmit` was the one path that started a group's lattice over. It still produced the same bytes, but it threw away GPU work to do it, and it is gone.
- A change that moved a mesh's bytes here would be a defect. The verification request below compares the cold bake's mesh store with the previous build's.

## What each system becomes

| System | Becomes |
|---|---|
| `MemoryAccount` and its rows | The one owner of the answer. Keeps the play bar, device pools and ladders. Loses the forced allowance (`TryReserveForced`, `PassForced`, `HoldsForced`, the passed and finishing totals, `ProgressAllowance`, `FitsMachine`), the authoring working set and floor, and the spare reservation (`TryReserve(peak, spare)`). Gains `TryReserve(peak, alone)`, never-refused authoring charges and the `Alone`, `Overrun` and `AuthoringWaits` counts. |
| `HostMemory.HeldBytes` | The one figure for what a process holds, read by the account (`ReadBeyond`, now in every process) and the CLI (`HostProbe`). |
| `HostMemory.PrivateResidentBytes` | Stays as a row input and a reading in `host.memory` and the startup bench. No admission reads it. |
| `AuthoringMargin` | The one margin, read by the account and the CLI. |
| `AuthoringFloor` | Deleted. |
| `HostLoadThresholds` | Reads the one margin. Keeps the commit reserve, CPU and disk thresholds, which are the CLI's alone. |
| `HostStartTracker` | Learns from holds as from starts. |
| `HostProbe` | Reads `HeldBytes`. |
| `OwnedBuffer.Grow` | Unchanged. Its refusal can no longer come from authoring storage. |
| The bake's readmission (`Readmit`, `PeakFloor`, `Readmitted`) | Deleted. |
| The bake's forced jobs (`ForcedAdmissions`, the take's and the readback's forced reservations) | Deleted. Replaced by the alone rule. |
| The refinement queue (`Refinement`, `RefinementsHeld`, `RefinementDeferred`) | Deleted. The refinement runs as an ordinary stage under the group's one admission. |
| `SdfMeshPathBakeRoomLawTests` | Rewritten for the new rules: a bake on an account with no room meshes every group alone, and gives every reservation back. |

## Mechanical checks per step

1. Account: `Puck.Hosting` builds, and `MemoryAdmissionLawTests` and the other account laws build and pass. Forced-allowance laws are deleted, and a law shows an authoring charge past its reservation is granted and counted.
2. Bake: `Puck.SdfVm` builds, and `SdfMeshPathBakeRoomLawTests` builds.
3. CLI: `Puck.Cli` builds, and the host-admission laws build.
4. The whole: Release builds of `Puck.World` (with SPIR-V) and `Puck.Cli`, `puck scan --only duplicates` and `puck docs links`.
5. Readings, the lead's: below.

## Readings that decide it

A cold D3D12 bake of `worlds/debug/debug.puck` into an empty `--cache-dir` on the RTX 4070, with `host.memory` at 40 s, mid-bake (about 110 s) and at settle. It passes when:
- **the account sees what the process holds:** `held` plus `private-beyond-held` is within 5% of `HeldBytes` (`process-held`) at all three points, and the `native-allocator` row's residual is at most 10% of what its owners name, plus 256 MiB, mid-bake and at settle;
- **admission schedules:** `refusals` (play) and `alone` are each under 50, and the bake's done line reads `alone` under 50 with `deferred` counting the waits;
- **nothing admitted fails:** no `work failed` and no `readmitted` line, and `discarded` in the done line is 0;
- **the machine keeps its floor:** the OS's available memory never falls below the margin (an eighth of installed memory, 3.9 GB on 31 GB) at the readings, apart from what a group admitted alone took;
- **the output is unchanged:** the mesh store's entries for the debug world have the same bytes as a cold bake of the base build.

The RTX 2060 machine repeats the cold bake. It passes with no `work failed` lines and the same five figures.
