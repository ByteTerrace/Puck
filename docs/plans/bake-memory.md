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

**RTX 2060 machine** (6 GB of VRAM), a cold D3D12 bake of the debug world under a 6 GB host budget and a 4.83 GB device budget. WARP's JIT held 2.7 GB until about mid-bake, so the run carries no timing. Readings are `host.memory` at three points, in GB:

| | 69 s | 189 s (1,235 of 1,460 groups pending) | 918 s, done |
|---|---|---|---|
| Account live / reserved | 0.14 / 0.07 | 2.15 / 2.40 | 2.45 / 2.45 |
| Native allocator committed (peak) | 0.12 | 2.71 (3.70) | 3.25 (4.95) |
| Managed heap | 1.95 | 2.04 | 2.00 |
| Private committed / resident | 3.63 / 2.83 | 8.59 / 5.94 | 10.93 / 5.46 |
| Host pool held / peak / room | 0.40 / 0.40 / 5.51 | 0.88 / 3.62 / 1.05 | 2.38 / 4.61 / 0.64 |
| Refusals / forced jobs | 0 / 0 | 88 / 69 | 1,729 / 974 |

- `mapped` stayed under 0.3 GB: this driver maps its shader cache 1 MB at a time, not whole as on the RTX 4070. Driver-mapped graphics memory was 4.58 GB committed and 0.46 GB resident at the end.
- This run had 2 `work failed` lines (94 in a run under heavier pressure) and 87 `readmitted` lines. Each `work failed` was a `HostMemoryRefusedException` in `FinalLattice.Values` → `OwnedBuffer.Grow` (49 KB or 186 KB) inside `Decode`/`Complete` from `SdfMeshBakeGpuWork.Read`, whose catch calls `Abandon(batch, sampled: true)` and throws the sampled GPU work away.
- `play-refused` marks: 15, beside 10 `past-limit`; the heavier run had `play-refused:3408` of 5,409 refusals.

**Steam Machine** (Linux, RADV), a cold Vulkan bake of the official world at 1920×1080 into an empty store, before the pool. Readings are `host.memory` at three points:

| | 52 s | 127 s | 226 s, settled |
|---|---|---|---|
| Account live / reserved | 95 MB / 69 MB | 1.81 / 1.67 GB | 932 MB / 0 |
| Host pool held / room | 228 MB / 6.98 GB | 643 MB / 1.87 GB | 1.20 / 4.14 GB (peak 4.04 GB) |
| Refusals / forced jobs | 0 / 0 | 402 / 180 | 1,318 / 627 |
| Machine limit | 7.27 GB | 5.69 GB | 5.34 GB |
| Private resident | 1.97 GB | 4.73 GB | 4.31 GB (peak 6.56 GB) |
| `host.mapped` | 349 MB | 364 MB | 335 MB |

- No `work failed` lines. RADV maps no driver cache: `host.mapped` is the runtime's code and libraries (.NET's double-mapped JIT at 167 MiB, then the libraries).
- `/tmp` is tmpfs here, and held 5.4 GB of a bake store placed there and about 4.6 GB of logs. `MemAvailable` counts tmpfs as used, which is most of the machine limit's fall from 7.27 to 5.34 GB: memory no owner names and the process cannot refuse.

Earlier, the official world's whole-world CPU audit was once killed by earlyoom. Freed workspace stayed in glibc's arenas until the CLI installed mimalloc. Its audit peak reached admission only as a fixed fallback (`HostLoadThresholds.DefaultPeakGb`), because a hold never teaches `HostStartTracker` a learned window.

## What the measurements say

1. **What a driver maps differs by machine.** On the RTX 4070 the shader cache is mapped whole when the device opens: 8 GB resident before any bake work, following the cache's accumulated size, not this run's compiles. On the RTX 2060 it is mapped a megabyte at a time and stays under 0.3 GB. RADV maps none, and there tmpfs is the unseen memory instead. It is memory the process does not own and cannot refuse, so it can only be read from the OS's available memory, and every budget has to start from that rather than assume either case.
2. **The account sees about half of what the bake holds.** At its peak the bake's private resident memory was 9.5 GB against an account peak of 5.06 GB. Three things make up the difference:
   - the native allocator's committed pages beyond what its owners hold (up to 1.5 GB of slack, freed pages not yet returned);
   - a 1.7 GB managed heap with almost nothing named;
   - runtime and driver private memory of about 0.7–1.0 GB.
3. **Admission thrashes instead of scheduling.** In one three-minute bake there were 3,761 refusals and 2,345 forced jobs. Work asks, is refused, and is forced through, so the account's answer is neither a budget the bake plans to nor a limit it keeps.
4. **Admitted work can still be refused.** On the RTX 2060, a job admitted before its GPU submit asks for its decode memory after the GPU work is done, and a refusal there discards the work. Admission does not reserve what an admitted job needs to finish. The 2060's failure is inside the account (refusals and forced jobs growing through the bake while live lags the allocator's and the collector's commit); the 4070's is that and the memory outside it. One design covers both.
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

## Inventory: every memory mechanism the bake and host admission use

Each row is a mechanism as the code had it, the question it answered, and what it overrode or contradicted. The model below replaces the ones it names.

| Mechanism | The question it answered | What it fought |
|---|---|---|
| `MemoryAccount` play limit (`LimitOf`, `Fits` for play) | May play storage take more of the host pool? | The authoring room: both read the same free memory, each less the other's bytes |
| The authored host bar (`SetHostBar`, `FitsHostBar`) | Does play stay inside the device profile's budget? | Authoring on the play bar (`SetAuthoringOnPlayBar`), and the forced job, which spent the bar's headroom |
| The machine-derived budget and operator cap (`DefaultBudget`, `SetBudget`) | What may the host pool spend with no bar? | The machine's room, which a cap subtracts the private bytes from and a reading does not |
| Headroom (`Headroom`) | What does play never spend? | The authoring floor, a second, different floor for the same machine |
| The authoring margin (`AuthoringMargin`) | What free memory does a bake leave the machine? | The working set and the floor, which let authoring go past it |
| The authoring working set and floor (`AuthoringWorkingSet`, `AuthoringFloor`) | May a bake always keep a little in flight, whatever other programs take? | The margin: they admitted past it, and charges past a reservation were held to the floor, not the margin |
| The authoring and play split (`MemoryAllowance`, `Apart`) | Whose budget does storage draw on? | Itself: a player's build moves authoring onto the bar, so one owner answered to two rules by build |
| The forced job (`TryReserveForced`) | How does work progress when nothing fits? | Every refusal: the refused work was forced through, so a refusal stopped nothing |
| The passed and finishing totals, the progress allowance (`PassForced`, `ProgressAllowance`) | How does the forced allowance move on without deadlocking? | The room: passed reservations stood past it by a cap that only grew, and a holder could pin the allowance |
| The take's forced admissions (`ForcedAdmissions`, four a bake) | Does a bake always keep its refinement door fed? | The account's refusal of the same group a moment before |
| The refinement door (`Refinement`) | Is a group's refinement admitted once its plan is known? | The take's admission, which the same group had already passed; both could force |
| Readmission (`Readmit`, `PeakFloor`) | What happens when an admitted stage is refused? | Admission itself: admitted work was refused, its storage freed and its lattice started over |
| The readback window and its waits (`ReadbackOwner`, `PromiseReadback`) | Do a bake's GPU answers always have room? | The groups' admissions, which the window had to come before, and the forced job it borrowed |
| The decode's lazy allocation (`FinalLattice.Values` on first use) | Where does a slab's answer land? | Admission: it allocated after the GPU work, on the reader thread, outside every reservation |
| The sample cache's drops (`SdfMeshStore.KeepSamples`, `TryReadSamples`) | May a sample set be kept or read? | Nothing: a cache miss is derived again. It stays |
| The library copy's park (`Park`, `ResumeParked`) | What happens when play's room refuses a landed mesh's copy? | Nothing: the copy waits for play's room. It stays |
| A store read's wait (`TryReserveWithin`) | May a store read take workspace, and how long does it wait? | The forced job, which it fell back to |
| Reclaim (`ReclaimForAuthoring`) | Is the room short only because of the process's own garbage? | Nothing, but it ran at every refusal |
| Pressure and trims (`NotePressure`, `ServicePressure`) | When do play's caches give back? | Authoring standing past the room, which the forced totals were subtracted from to keep it quiet |
| `HostMemory.HeldBytes` and the beyond figure (`ReadBeyond`) | What does the process hold that no owner names? | Nothing; it reads what the OS's free memory already counts |
| `HostLoadThresholds` | May the CLI start another process? | The account: its pressure floor was a separate eighth of the machine |
| `HostStartTracker` | How much will a start grow? | Holds: followed while they ran and never recorded, so an audit stayed on its fallback |
| `HostProbe` | What does each running Puck process hold? | The account: it read the private working set, where the account reads held bytes |

The known fights are refusal against force, readmission against admission, and the play bar against authoring. A fourth sits under them: every admission read the OS's free memory at the moment it asked, so the budget moved under the bake with every allocation, the bake's own included.

## The model

One rule set, after TigerBeetle's ("TigerStyle"): a budget read from the machine, carved into fixed slots, a limit on everything, and nothing allocated after admission. The bake's workload cannot be sized when the process starts, so the budget is read when a bake starts and follows the machine while it runs, and the places the bake departs from static allocation are stated below.

### The invariant and its doors

**Nothing admitted is refused.** A slot is the only place memory refuses work, and a refused job holds nothing and waits.

- **The admission door:** `MemoryAccount.Owner.TryReserve` for an owner of the authoring allowance. It takes a slot from the authoring pool, or returns false and the job waits. No authoring reservation is admitted any other way: there is no forced job and no admission past the pool.
- **The charge door:** `MemoryAccount.Owner.TryAcquire`, which every metered allocation reaches (`OwnedBuffer`, `RentedScope`, `OwnedLongMap`, `AllocateArray` all charge through `IAllocationObserver.Acquire`). For an authoring owner it never returns false. A charge past the owner's slot is an estimate error, granted and counted (`MemoryAdmissionReading.Overrun`).
- **So** a `HostMemoryRefusedException` can no longer come from authoring storage. `Readmit`, `PeakFloor` and the reader's refused decode are unreachable, and are deleted.
- **The answer path allocates nothing.** The take allocates the final lattice's samples (`FinalLattice.Allocate`) right after the group's slot is taken, before the slab is submitted. `Values` and `Materials` read that storage and never grow it, so the GPU reader thread does no allocation.
- **Where it stops:** play storage that gives way still refuses (a cache, elastic storage past the play bar, a store read's workspace). Those callers do without or wait, as before. They are play's, not admitted bake jobs.

### The budget, read and followed

- **When:** a pool is carved when the first authoring slot is asked for while no slot is held. The next bake, once every slot has come back, carves again.
- **While slots are held, the pool follows the machine and never takes a slot back** (`MemoryAccount.ResizeLocked`). A refused slot reads the OS again (at most every quarter second) and grows the pool by the room come back past its free slots, in slots of the largest classes it holds, when that room is at least a 256 MiB slot. A slot coming back while the room has fallen more than a 64 MiB slot under the free slots is retired rather than freed, largest classes first, keeping a gibibyte across the classes. So a carving read at a transient moment (other programs' builds holding memory as the bake starts) does not hold the bake small for its whole run, and a machine that grows short shrinks the pool only as work ends. `host.memory`'s `pool-resizes` counts both.
- **What:** the OS's admissible memory (free physical memory, no more than what is left of the commit limit), read fresh at the carving, plus what the account's owners held at that reading, less the margin (`AuthoringMargin`: an eighth of installed memory, at least the headroom), less what the host pool holds and has promised. The process's own garbage is given back first (`ReclaimForAuthoring`), since a carving that counted it as used would keep the bake small for its whole run: the native allocator returns its freed pages at every carving, and a managed collection runs when enough has been allocated since the last one to free anything.
- **Memory the process cannot refuse comes out first, by construction.** The driver's mapped shader cache, mapped files, images, code, the runtime's and collector's heaps, the allocator's slack and files on a memory-backed file system (Linux's tmpfs, which `MemAvailable` counts as used) are all resident when the carving reads the OS, so its free memory already leaves them out. What fills tmpfs after the carving takes from the margin, as any other program would, so a mesh store or a run's logs never live on tmpfs: a store there is the bake's own output held twice, once in the process and once in the file system's memory. The account credits back only its own owners' bytes. On the RTX 4070 the 8 GB cache is gone from the 18.3 GB free at boot before the bake's carving reads anything.
- **The walk** (`HostMemory.WalkProcess`) names those bytes in `host.memory`'s `mapped` and `runtime-and-driver` rows. It explains the budget and does not compute it.
- **The carving prints one line:** `[memory.pool]` with the budget, the margin and the slots of each class.

### Slots by size class

- **Classes:** five, each four times the last: 4, 16, 64, 256 and 1,024 MiB (`MemoryAccount.SlotBytesOf`). A request takes the smallest class that holds it, or a larger one when its own has none free. Finishing work past the largest class grows the progress slot (below); any other peak past it takes a largest slot and overruns it, which the sampling job's bound (about 0.55 GB) keeps from happening.
- **The progress slot:** one 1,024 MiB slot that only work finishing an admitted job may take (`TryReserve(peak, finishing: true)`: a group's refinement and its contour). It exists in every carving, even one whose budget is smaller. It is why no admission is ever forced: while any finishing job is admitted it will end and give its slot back, and while none is, the progress slot is free for the head of the queue.
- **The progress slot grows to the largest finishing job** (`MemoryAccount.TakeProgressLocked`). A finishing job's peak is not bounded by the lattice alone: the contour holds up to about 960 bytes a crossing edge, and the crossings are known only once the surface rows are chosen (the moon's largest group crossed 1.09 million edges and held 970 MB in its contour). A finishing job past 1 GiB takes the progress slot and grows it by free slots, largest first, to its peak, keeping what it has while it waits for the rest. No group is admitted while it waits at the door, so the jobs still running end and their slots come to it.
- **A job larger than the pool runs past it, counted, never silently.** Its wait ends only if some slot can still come back. The pool knows which holders are waiting at the finishing door (their finishing ask refused) and which hold a bake's readback window for the jobs in flight (`TryReserveStanding`); when every other holder is one of those, nothing will come back until this job runs, so it runs with what it could take, alone among running jobs, and `host.memory`'s `past-pool` and `past-pool-largest` count it and the bytes it ran past by. The door asks its queue a second time when a pass refuses an entry for the first time, so the job is asked again the moment the last other holder starts waiting.
- **The rest of the budget** is carved into whole slots and no more: each class its fifth, and what the fifths leave over in slots of the largest classes it holds, so a class may have no slot of its own and its jobs split a larger free slot or merge smaller ones. A floor of one slot a class would carve past the budget: on the RTX 4070's 2.96 GB it adds a 1 GiB slot the budget does not hold, 3.49 GB of slots in all. A budget under the least carving (one slot of each class and the progress slot, about 2.3 GiB) still carves exactly those, so a sampling job or readback window of any size has a slot to wait for, and the carving line marks it short.
- **The shares follow the work.** The even split is only the starting shape. A job whose class has no free slot splits the smallest larger free slot into four of each class below it, down to its own, or else merges free slots of smaller classes, largest first, whose bytes make one of its class (`MemoryAccount.TakeClassLocked`). The sizes divide each other, so the merge makes the bytes exactly whenever enough are free. A split or a merge moves free bytes between classes and never adds any, so the bytes carved stay the budget's, and no class starves while the pool's free bytes would hold its job. A fixed split would: if the debug world's groups were all 64 MiB jobs, the 4 and 16 MiB classes' two fifths of the budget would sit idle and the bake would run at three fifths of the concurrency its budget allows. Learning the split from earlier bakes, as `HostStartTracker` learns peaks, was weighed and not taken: a cold bake carves once, so a learned split helps only the next bake, and splitting and merging give the same shape within the first bake.
- **A slot is a reservation, not a region.** Taking one sets the owner's reservation to the slot's size, which the account counts as promised, so play's limit sees it. Allocation still goes through the process's allocator (see "Departures").
- **A slot moves down, never up, without asking.** A job that narrows its peak (a plan known, a stage finished) moves to a smaller class if one is free and gives the larger slot back. A job that needs more takes a larger slot only through the admission door, where it may wait.

### Jobs

A group's bake is two jobs, because its second job's size is not known until its first job's GPU work answers.

1. **Sampling.** Admitted at the take that dispatches its final lattice's first slab. Its slot holds what the group already holds plus the lattice's samples and its refinement plan (`AdmissionPeakOf`). The samples are allocated at admission, before the submit. The job ends when the last slab lands and the refinement is planned.
2. **Finishing.** Admitted at the refinement door, sized exactly from the plan (`PeakOf` with the planned fine samples), before the fine samples are submitted. It takes its slot with `finishing: true`, giving the sampling slot back in the same step. It runs through the refinement, the surface rows, the creases, the material points, the contour and the landing, and narrows its slot as each stage ends. The contour holds far more than any earlier stage, in proportion to the lattice's crossing edges, which are known only once the surface rows are chosen. So the job grows its slot then, at the same door (`AwaitContourRoom`), by what the contour will hold (`SdfSampledLattice.ContourWorkspaceBytes`: 960 bytes a crossing; measured at most 812 and on average 711 over the Moth lab's 332 groups, and 930 on the moon's largest group, 1.76 million crossings, on the CPU audit, since the buffers that grow by doubling hold more slack the larger the surface; the quad lists start at their final size, a quad a crossing), and its rows reach the GPU only once it holds that slot. The done line's `contour-held` prints the measured bytes a crossing beside the estimate, and the contour that went furthest past it.

A refinement waiting at the door holds back every new sampling admission, so the room that comes back goes to finishing work first. A bake's readback window (`ReadbackBytes`, 64 MiB) is a slot of its own, taken before any group is admitted and held while any is.

### Limits

| Count | Its limit |
|---|---|
| Admitted jobs at once, every bake together | The pool's slots, plus the progress slot |
| Finishing jobs at once | The slots of their classes and above, plus the progress slot |
| Readback windows | One a bake, each a 64 MiB-class slot |
| Answers in flight | A bake's readback window (`ReadbackRoom`) |
| GPU batches in flight | `SdfGpuWork.SlotCount` |
| Entries waiting at the door (refinements and contours) | The groups holding a slot; the door starts every entry whose peak it can reserve, so an entry behind a refused head never keeps the slot the head waits for |
| Parked library copies | The groups that held a slot when they finished |
| Stages queued on the bake's workers | One a group at a time, except a mesh's pieces (`LandPieces`): admitted jobs times their pieces |
| Groups waiting for admission | No limit: they hold a lattice's description and no storage |

### Departures from static allocation

- **The budget is read per bake and followed while it runs, not fixed per process.** A World runs for hours, play's memory grows and shrinks, and other programs come and go. A budget read once at boot would be wrong by the first edit, and one read once a bake is wrong whenever the bake starts beside a passing build.
- **A slot is a reservation, not a preallocated region.** The bake's storage is a dozen growable structures (lattices, contours, cuts, mesh levels) whose sizes follow the geometry. Carving physical regions would need an allocator inside each slot, and fragmentation inside it would need slack the slot does not have. The process's allocator (mimalloc) already gives each worker its own heap. A reservation gives what static allocation is for here: a known peak and no refusal mid-job.
- **A job's estimate can be wrong.** A charge past the slot is granted, because refusing it would lose admitted work, and it is the one way a bake can still take more than its budget. So it is counted: `host.memory`'s `overrun` is the most bytes authoring owners have held past their slots at once, summed over the owners, and `overrun-charges` the charges that went past. Each group's most past its slot is put down to the stage that made it, and the bake's done line prints `overrun=[stages,worst:group/stage/bytes]`. A sum of the charges past a slot would count a buffer's every doubling, so the figure is held bytes, not charged ones. Overrun past its bar (below) is a defect in that stage's estimate (`PeakOf`, `AdmissionPeakOf`), fixed there.
- **The least carving can overcommit a small machine.** On a machine whose budget is under the least carving, the jobs in its slots may take the machine below its margin, and the OS pages. That is the floor the scene sets, and the carving line says so.
- **The budget follows play mid-bake only through the machine.** Play storage that cannot give way is admitted past its limit and counted, and play grows while slots are held (the meshes the bake lands are play's); the pool sees what play took as the OS's free memory falls, and retires slots as they come back.
- **Managed allocations on the bake's paths stay.** A scheduled stage allocates its closure and the worker's wrapper, about four small objects (under 200 bytes); at about ten stages a group, the debug world's 1,460 groups allocate about 3 MB of them over a cold bake. The managed heap the readings show (1.7 to 2.0 GB) stands before the bake starts and stays flat through it on both machines, so it is the World's state, not the bake's. Pooling the closures would add a stage-kind switch over sixteen call sites for no measurable saving. The done line's per-stage `alloc=` figures name the stages that do allocate, and a stage they name is fixed where it allocates.

### Accounting

- **What the account names is checked against what the allocators hold.** In a World (which always sets a host bar), the account samples the process's own bytes (`HostMemory.HeldBytes`) every quarter second off the frame's thread, and `private-beyond-held` is that figure less what the owners hold, so it says nothing of whether the owners are right. What can fail is each physical row against what its owners name: the `native-allocator` row (the allocator's arenas' resident pages) against the bake owners' native bytes, and the allocator's committed peak and the process's private resident peak against the pool's budget (the readings below).
- **The pool does not depend on the unnamed bytes.** Its budget is read from the OS, which counts them.
- **Each peak names its parts.** The allocator's committed peak and the private resident peak are whole-process figures, so a peak past the budget does not say whose bytes it holds. At the sample that reads each peak, the account keeps who held what (`MemoryPeakSplit`): authoring's owners and the slot bytes they had not allocated yet, play's owners (the meshes the bake landed, which are play's and grow for the whole bake), the host-placed device blocks, the bytes no owner names, the allocator's commit against what owners name in it, and the collector's commit. `host.memory` prints them as `private-resident-peak-split` and `allocator-peak-split`. Authoring's own bytes past its slots are already in `overrun`, including the mesh store's queued writes (`mesh-store-writes`, an authoring owner with no slot, bounded at `SdfMeshStore.MostPendingWriteBytes`, 512 MiB).
- **The allocator's slack is returned promptly.** A bake worker returns its thread's freed pages as each stage ends (`MemoryAccount.ReturnThreadMemory`, the existing door, at most every half second a thread), not only when it goes idle (`WaitIdle`), which a saturated pool never does. On the RTX 4070 that left up to 1.5 GB of `native-allocator` residual mid-bake.
- **The managed heap** (1.7 GB, almost none of it named) is the World's own state, not the bake's. It stays a measured row.

### One answer for every admission

- **The margin.** `HostLoadThresholds`' pressure floor (`PressureRamGb`) is the account's margin (`MemoryAccount.AuthoringMarginOf`). The CLI's start admission and a process's own pool leave the machine the same free memory.
- **What a process holds.** `HostProbe` reads each start and each hold by `HostMemory.HeldBytes`, the figure the account samples, not the private working set alone.
- **What an audit reaches.** A hold teaches `HostStartTracker` its peak as a start does: other processes record a live hold's tree and its last peaks when it ends, and the holding process records its own peaks as its hold ends (`WorldAdmission.HoldHeavy`'s hold calls `HostStartTracker.Finish`), since no process reads its own hold. An offline bake's admission then uses a learned window, not `HostLoadThresholds.DefaultPeakGb`.
- **Which window an audit teaches.** An offline bake's profile keeps its document (`HostStartProfile.Class`): a whole-world run of `official` (about 6.6 GB on the Steam Machine) and a selection of its prototypes (about 3.5 GB) would otherwise share one window. A whole-world run names its world; a selection names none, so selections share the document-less window. Only a windowed World's observations also teach, and its estimate falls back to, the any-document window (`SharesAnyDocument`); an offline bake of a document this machine has not measured starts from the fallback.
- **The audit's own work is not admitted yet.** Its per-mesh audit tasks (`MeshCommand`'s `AuditAt`) run beside the bake outside the account, about 0.45 GiB above a serial run on the Steam Machine's nine-prototype set. Admitting them means metering what `SdfMeshAudit` allocates (its evaluators and sample arrays are managed and unowned) and estimating it per mesh; until then the pool's budget, read before they start, does not see them. Open work below.
- **Linux memory pressure** (`/proc/pressure/memory`) is not read: the carving reads the OS's available memory once and no admission waits on a pressure signal, so a faster pressure trigger has nothing to drive. It becomes useful if the carving ever re-reads mid-bake.
- **The CPU audit** (`MeshCpuBake`) runs the same `SdfMeshPathBake` on `MemoryAccount.Shared`, so its groups take slots from the same pool by the same rules as a World's.

### Degrading

- **With less memory than the scene wants, the bake runs fewer jobs at once, never different jobs.** Fewer slots means fewer groups in flight, down to the progress slot's one finishing job.
- **The output does not change with memory.** No tier is stepped down for memory, because a tier chosen by memory would make a mesh's bytes depend on the machine and on admission order. A mesh's bytes depend only on its group's plan, lattice and samples, none of which reads the pool.
- **How it says so:** the `[memory.pool]` carving line; `host.memory`'s `authoring-waits`, `overrun` and `refused-by` (each refused owner with the door that refused it: `reserve`, `cache` or `past-bar`); the bake's done line, with `deferred`, `refine-waits`, the admission wait, `overrun` and `contour-held`.
- **Why play can be refused during a bake.** Play's limit is the machine's limit less what authoring holds and has promised. The carving leaves play the margin less the headroom (3.7 GB on the RTX 4070) to grow into, and two things eat that room after the carving: authoring holding past its slots (overrun is authoring's bytes, taken from play's limit one for one), and the process's unnamed bytes growing (the allocator's slack, the driver, the collector), which lower the machine's measured room without any owner's say. The first is the estimates' to close; the second is what the per-stage page return and the carving's reclaim keep down.

### Determinism

Admission decides only when a job runs, never what it computes. The deleted `Readmit` was the one path that started a group's lattice over. It produced the same bytes, but it threw away GPU work to do it. A change here that moved a mesh's bytes would be a defect, and the readings below compare the mesh store with the base build's.

## What each system becomes

| System | Becomes |
|---|---|
| `MemoryAccount` authoring room, margin, working set and floor | One margin, read at the carving. The working set and floor are deleted. |
| The forced job, the passed and finishing totals, `ProgressAllowance`, `FitsMachine`, the spare reservation | Deleted. The progress slot replaces them. |
| The authoring and play split | Stays: play is held to its bar and the machine's limit, authoring to the pool. |
| The take's forced admissions, the readback's forced reservation, `WantsRoom` as a force gate | Deleted. `HeavierWantsRoom` still gives a heavier residency's bake the first claim on freed slots. |
| The refinement door (`Refinement`) | Stays as the finishing job's admission, with no force: it takes its slot with `finishing: true`. |
| Readmission (`Readmit`, `PeakFloor`, `Readmitted`) | Deleted. |
| The lazy decode allocation | Deleted. `FinalLattice.Allocate` runs at admission. |
| The readback window | A slot. |
| The sample cache's drops, the library copy's park | Stay, as play's. |
| A store read's wait | Stays. With no forced job, a store read waits, or is admitted alone while no other host owner holds a promise. |
| Reclaim | Runs before a carving: the native pages every time, a managed collection when enough was allocated since the last. |
| Pressure and trims | Stay, for play. |
| `HostMemory.HeldBytes` | The one figure for what a process holds, read by the account and the CLI. |
| `HostMemory.PrivateResidentBytes` | A row input and a reading; no admission reads it. |
| `HostLoadThresholds` | Reads the one margin. |
| `HostStartTracker` | Learns from holds as from starts: a hold's tree reports its working set (`HostLeaseHold.WorkingSetGb`), so its peaks are an observation, and an offline bake is no longer exempt from being taught. |
| `HostProbe` | Reads `HeldBytes`. |
| `OwnedBuffer.Grow` | Unchanged. Its refusal can no longer come from authoring storage. |
| `SdfMeshPathBakeRoomLawTests` | Rewritten for the pool. |

## Checked against the audit

A findings-only audit of the same code, by another model family, was read against this inventory; the commit that builds the model lists the findings it settles. These stand, each for its reason:

- **Play storage that cannot give way commits past what a reservation would decline** (`FitsHostBar` alone): that is the play floor, admitted past its limit and counted, and the pool's next carving reads what it took.
- **Native and managed growth share no door:** managed allocation on the bake's paths is small (see departures), and the allocator's slack is returned at each stage and each carving.
- **The sample cache's read reserves its payload on two owners:** the second reservation is the read's own workspace, a play owner's, and the double count costs a cache miss, never admitted work.
- **`OwnedBuffer.Grow` charges both buffers on a discard growth:** for authoring it now only adds to `overrun`, which the done line attributes to its stage.
- **A readback window is held for an idle answer path:** it is one 64 MiB slot a bake, the limit on its answers in flight.
- **CPU answers are held twice, managed and native:** the managed copy lives for one batch.
- **The CLI judges commit apart from free memory:** a start's commit comes before its residency, so the two are different questions; the margin they leave is one (`AuthoringMarginOf`).

## Open work

- **A play copy parked holds its product without a slot.** A landed mesh whose copy into the library play's room refused waits parked (`Park`) holding the mesh, with its slot given back, and nothing bounds how many wait. It is play's room that refuses, so the bound belongs with play's, in the streaming plan.
- **Size the rest of the contour's lists from its crossings.** The partitions' plane and hand-off lists in `SdfDualContouring.ExtractRefined`, the merged lists and the speck pass still grow by doubling from empty, which is why a large surface holds more bytes a crossing than a small one. Started at their final size, the estimate can come down toward the 520 bytes a crossing the contour names, and every finishing job reserves less.
- **Contour by chunk.** The contour's working set grows with the group's crossings (up to 960 bytes each), and no bound on a group's lattice bounds its crossings, so the progress slot grows to the largest finishing job and a job larger than the pool runs past it. Contouring a group in slabs of crossings, each slab's vertices and quads published before the next is built, would bound the contour's working set by the slab and make every finishing job fit a fixed slot. It must leave the mesh's bytes unchanged (vertex and quad order included), which is what makes it its own piece of work.
- **Admit the CPU audit's per-mesh tasks through the pool**, once `SdfMeshAudit`'s storage is metered through an owner and sized per mesh (above).
- **Slots as regions.** If the overrun count stays at zero across the debug world, the official world and the gallery, a slot can become a mimalloc arena (`mi_reserve_os_memory_ex` with an exclusive arena and a heap in it), and the bake's allocations then come from the slot itself.

## Mechanical checks per step

1. Account: `Puck.Hosting` builds. The account laws build; laws pinning the forced allowance are deleted, and a law shows an authoring charge past its slot is granted and counted.
2. Bake: `Puck.SdfVm` builds, and `SdfMeshPathBakeRoomLawTests` builds.
3. CLI: `Puck.Cli` builds, and the host-admission laws build.
4. The whole: Release builds of `Puck.World` (with SPIR-V) and `Puck.Cli`, `puck scan --only duplicates` and `puck docs links`.
5. Readings, the lead's: below.

## Readings that decide it

A cold D3D12 bake of `worlds/debug/debug.puck` into an empty `--cache-dir` on the RTX 4070, with `host.memory` at 40 s (the pre-bake baseline), mid-bake (about 110 s) and at settle, and the `[memory.pool]` line. It passes when:
- **the account sees what the bake holds:** the `native-allocator` row's residual is at most 10% of what its owners name, plus 256 MiB, mid-bake and at settle; and at the allocator's peak (`allocator-peak-split`), `allocator-unnamed` is no more than the baseline's allocator commit less what its owners named then, plus 256 MiB;
- **the bake stays in its budget:** at the private resident peak (`private-resident-peak-split`), `authoring` is no more than `authoring-budget-peak` plus the overrun bar below, and `unnamed` no more than the baseline's private resident bytes less what its owners and device blocks held then, plus 10% of the budget for the bake's managed and runtime bytes no slot names. `play` is not the bake's: it is the meshes the bake landed and what play does meanwhile, which play's own bar bounds. The whole-process peaks (`allocator-stats-committed-peak`, `private-resident-peak`) count play's growth with the bake's, so on their own they say nothing of the pool, and the split is what decides;
- **admission schedules:** play `refusals` are under 50, and `refused-by` names who was refused if not; `overrun` bytes are at most 2% of the authoring bytes held at the bake's peak, and the done line's `worst` names the stage to fix if not, with `contour-held`'s measured bytes a crossing at or under its estimate; `past-pool` is 0 on a machine whose budget holds the scene's largest finishing job, and otherwise names how far past the pool that job ran;
- **nothing admitted fails:** no `work failed` and no `readmitted` line, and `discarded` in the done line is 0;
- **the machine keeps its floor:** the OS's available memory at the readings is at least the margin (an eighth of installed memory, 3.9 GB on 31 GB) less the progress slot;
- **the output is unchanged:** a store entry's bytes carry the build's bake identity, so they differ between any two builds and cannot show it. `puck mesh audit --cpu` bakes each group offline through the same `SdfMeshPathBake` and prints its mesh (triangles, vertices, every level's triangles and error, its extent and region bytes); the base build's and this one's print the same for the light, Moth and physics labs and the moon (`worlds/moon/moon.puck`), compared by the MD5 of their `levels:` lines and of every group's heading;
- **the bake is no slower:** a `puck measure` cold-bake wall-time pair, the base build against this one, under the quiet lease, shows no regression past its spread.

The RTX 2060 machine repeats the cold bake and the `puck measure` pair, and the Steam Machine the official world's cold Vulkan bake with its store off tmpfs, and each passes on the same figures. The Steam Machine repeats `puck mesh audit --cpu worlds/official`, which passes when it completes and prints its summary.

