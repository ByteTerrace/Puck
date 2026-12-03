# Data layout and memory on the CPU

Read this before changing a frame-thread or tick-path data structure, a cache,
a scratch buffer or a parallel worker, or when `host.frames` shows a
collection or a slow iteration. Back to [../SKILL.md](../SKILL.md). Each rule
names the Puck code that does it right or wrong and the measurement behind it;
a general claim cites two public sources ([sources](#sources)). The sibling
references cover what the JIT and the libraries do; this one covers what the
data costs.

## Measure it here

| Question | Tool | Reads |
|---|---|---|
| Did a frame collect, and how long did it pause? | `host.frames [frames] [budget-ms] [worst]` on a windowed World ([`HostFrameCommandModule`](../../../../src/Puck.Launcher/Commands/HostFrameCommandModule.cs)) | Collections by generation and GC pause time inside each worst iteration, beside produce and simulate. |
| Where does the heap sit? | `host.memory`, `host.memory collect`, `host.memory budget [host\|device] <bytes\|auto>` ([`HostMemoryCommandModule`](../../../../src/Puck.World/HostMemoryCommandModule.cs)) | Process and managed readings beside the process account's live, reserved, cached, retirement and metadata bytes, and mimalloc committed/reserved bytes, then each pool's physical rows (`MemoryAccount.ReadPools`: device blocks, native allocator, native direct, managed, runtime and driver from a page walk), each with what its owners name and its residual, the device's budget reading per segment beside the ledger's bytes placed there, the ledger's segment rows and the device families holding most. `collect` trims cache claims, compacts the LOH and asks mimalloc to collect. `budget` lowers admission without revoking live storage. |
| Who holds the large object heap? | `puck host heap --pid <pid> [--min-mib] [--depth]` ([`ManagedHeapWalk`](../../../../src/Puck.Cli.Gate/Host/ManagedHeapWalk.cs)) | The runtime's own heap dump over an EventPipe session on the target's diagnostics port (one suspended full collection): large-object totals and each tenant past the size by type and first holder, with `--depth` naming that holder's own holders as a chain, which finds the type keeping an array behind a list or a record. A managed tenant worth bounding becomes an owner: a storage owner reports through `IAllocationObserver` naming its `MemoryBacking`, a derived figure through `MemoryAccount.CreateSampledOwner`. |
| Does the server tick allocate? | `puck bench world` ([CLI reference](../../../../docs/reference/cli.md#puck-bench-world)) | Median and mean bytes a tick, standing and over three gallery walks. |
| Does this body allocate? | `AllocationWindow.Least`, `.Measure`, `.Total` ([`AllocationWindow`](../../../../src/Puck.Abstractions/Counting/AllocationWindow.cs)) | Least bytes over up to 16 windows, naming the sampled types when every window allocated. |
| Which stacks allocate in a running World? | `puck host allocations --pid <pid> --seconds <n> --output <file>` ([CLI reference](../../../../docs/reference/cli.md#puck-host-allocationswhat-another-process-allocates-by-stack)), then `--trace <file>` with `--thread`, `--from`/`--to` and `--focus` | Bytes by thread, type, call site and caller path, read from the allocation ticks, with every gen2 and long pause; a speedscope conversion weighs stacks by time and cannot answer this. |
| Which loop costs the frame? | `dotnet-trace collect -p <pid> --profile dotnet-sampled-thread-time` | Sampled frame-thread stacks; charge `Thread.PollGC` samples to the caller's loop ([review discipline](../SKILL.md#review-discipline)). |
| Is it cache misses or stalls? | `AMDuProfPcm -m ipc,l1,l2,cache_miss -c core=<n> -C -- <program>` on an AMD CPU (`<AMDuProf install>/bin`; metric names from its `-h`) | Per-core IPC and miss counts for a pinned harness. |

Take counts first; a timing beside them is the lead's, in its quiet window, as
the [skill](../SKILL.md) says. A pause time on a loaded machine is an
observation, not a verdict.

Read allocation ticks and GC suspension/restart events from the raw `.nettrace`
(for example with TraceEvent's `TraceLog`); a speedscope conversion is a CPU
stack view, not an allocation or pause report. Separate boot-to-bake-settlement
from the standing and walking windows, and state whether a collection count
includes higher generations (`GC.CollectionCount(0)` does). Aggregate suspension
intervals for pause time, not concurrent collection duration.
Do not add generation counters together: their counts are inclusive. The
`HostFrameTimeline.Describe` sum is filed in the engine job-system packet;
until it changes, use `host.memory`'s gen0 delta for an actual collection total.

## The steady frame and tick allocate nothing

A frame or tick that runs every 16.7 or 33 ms allocates no managed memory once
warm. A collection suspends every managed thread for its pause, and the World's
frame and tick share one thread today.

- **In Puck.** Presentation garbage comes from closures, rebuilt catalogs and
  per-call arrays; server-tick garbage from labels formatted on every
  disclosure check. `puck bench world` reads a tick's bytes.
- **Shape of the fix.** Reuse scratch that the owner keeps, so a capture writes
  into the buffers the last one left
  (`WorldBody.StepScratch`, [source](../../../../src/Puck.World.Server/WorldBody.SweepRefusal.cs));
  key a cache by what its derivation reads, not by an object a delivery
  replaces, or it is rederived every tick; build a default on first read
  rather than in an initializer the producer overwrites. Temporary arrays,
  lists and bit sets come from a `ScratchContext`
  ([source](../../../../src/Puck.Abstractions/Memory/ScratchContext.cs)):
  `using var x = context.Rent<T>(n)` or `context.List<T>()`, from the
  partition's or arena's context on the tick and from `ScratchContext.OfThread`
  in a single-threaded compile or layout pass. Never use a new `[ThreadStatic]`
  list for this ([the contract](../../../../docs/plans/engine-job-system.md#per-job-and-per-partition-scratch)).
  Sort a span with a struct comparer (`ItemThenIndexOrder<T>` for tuples
  tagged with their index), never with a capturing lambda, and hold a dense
  `ulong` set in `BitWords` or `BitSpan`. A region's or a box's items that a
  pass reads once are an enumerator, not a filled list
  (`ProgressiveBlueNoise.Region2D`, `WorldScatterGenerator.CellsTouching`).
  The analyzer's HOT001 refuses a capturing sort lambda in a runtime project,
  and HOT002 a string a loop makes only to look up or compare. HOT003 refuses a
  LINQ `ToArray`, `ToList`, `Distinct` or the like that a method marked
  `[HotPath]`, or a method it calls on every call, makes on every call: a new
  frame or tick entry point carries the mark
  ([the rules](../../../../src/Puck.Analyzers/README.md)).
- **Check:** zero `gen0` in `host.frames` across a standing and a walking read,
  and `puck bench world` at 0 B median. A hot allocation law uses
  `AllocationWindow` on a warmed, active path.

Sources: allocation volume sets how often the GC runs, survival sets what each
run costs, and a collection suspends the other managed threads ([MS-GC],
[MEMDOC]).

## A young collection costs what survives and what old objects point at

A gen0 marks from the roots and from every older object whose card says it
holds a young reference, then copies the survivors. Its pause grows with
survivors and with old-to-young references, not with the garbage.

- **In Puck.** A gen0 pause costs a large fraction of a frame, most of it
  marking through cards and compacting promoted survivors. Server GC collects
  rarely but pauses longer, so the World stays on workstation GC
  ([simulation tick packet](../../../../docs/plans/open-items.md#engine-job-system)).
- **Write fewer young references into old containers.** A long-lived
  dictionary, list or row table that takes a new object every tick marks a card
  and promotes that object. The irradiance cache keeps `ProbeData` values in an
  open-addressed table with publication arenas rather than a record class per
  probe sweep
  ([`SdfMeshIrradiance.ProbeCache`](../../../../src/Puck.SdfVm/SdfMeshIrradiance.cs)),
  and `HostLog` copies lines into one circular `char[]` rather than keeping a
  ring of strings ([`HostLog`](../../../../src/Puck.Hosting/HostLog.cs)).
- **A weak side table keyed by long-lived objects is not a per-frame GC cost
  on .NET 11.** `ConditionalWeakTable` is built on dependent handles, and
  before .NET 11 every young collection scanned every such handle, however old
  its key and value. Dependent handles now age with what they refer to, so a
  young collection skips the old ones
  ([.NET 11 post](https://devblogs.microsoft.com/dotnet/performance-improvements-in-net-11/),
  Write Barriers and Garbage Collection; dotnet/runtime#78746). Puck keeps many
  such tables as caches keyed by compiled definitions and package fragments
  (the pass extents in `SdfWorldPasses`, `TopologyCompilation`). A table that
  takes a new young value every frame still promotes it, like any old
  container. A gen0 pause compared across the SDK change includes this runtime
  gain, so read it apart from the workload's
  ([a runtime move](measured-changes.md#a-runtime-move-shifts-the-baseline)).
- **A finalizable object survives its first collection.** A finalizable object
  made per frame (a WinRT projection, for example) promotes through the
  finalization queue in every gen0; the desktop capture feed reads frames
  through the raw ABI for this reason.
- **Arrays of 85,000 bytes or more go to the LOH**, which only a gen2 collects.
  `WorldRenderEnvelope.TryFit` measures a placement by emission into reused
  storage, not by building a whole `SdfProgram` from empty, which churns LOH
  arrays for every placement a light switch flips.
- **Large scratch that comes and goes is native, never a rented array.** A few
  long-lived arrays keep large-object regions open while rentals of differing
  sizes leave gaps between them that no later rental fits, so the heap grows
  to many times its live large objects. Compacting treats that symptom.
  Scratch and tables of reference-free elements go in an
  `OwnedBuffer<T>` (through a `RentedScope`'s `Buffer` and `RentList` for a
  build's workspace), which is always native, grows by reallocation and leaves
  nothing for the collector; the allocator reuses the freed space across sizes
  and types. `RentedArrays` is for arrays under its shared-pool limit and for
  elements that hold references. Read a suspect with `puck host heap`: live
  large objects far below the heap's large-object bytes is this shape.

Sources: cards set by the write barrier and read by ephemeral collections
([BOTR-GC]); old-generation references keep young objects alive and promote
them, and finalization resurrects and promotes ([MEMDOC]); the LOH threshold and
its gen2 collection ([MS-GC], [MS-LOH]). Server GC gives each logical CPU a
heap and a collecting thread and larger ephemeral budgets ([MS-WKS], [MS-GC]),
so it collects less often; its longer pauses are why the World stays on
workstation GC.

## Collector settings in the World

[`Puck.World.csproj`](../../../../src/Puck.World/Puck.World.csproj) sets the
World's collector policy explicitly rather than masking managed churn with
collector knobs:

- **Workstation GC (`ServerGarbageCollection=false`), not server GC.** Server GC
  creates a heap and a high-priority collecting thread per logical CPU; its
  larger young-generation budgets space collections out at the cost of longer
  stop-the-world pauses across every managed thread and extra scheduler
  competition beside `JobPool` ([simulation tick packet](../../../../docs/plans/open-items.md#engine-job-system)).
  DATAS (`System.GC.DynamicAdaptationToApplicationSizes`) adapts server-GC heap
  counts and sizes and does not apply to workstation GC.
- **Background GC (`ConcurrentGarbageCollection=true`).** Background GC marks
  and sweeps gen2 and the LOH on a dedicated background thread with two short
  stop-the-world handshakes instead of one blocking full-heap pause, while
  allowing foreground ephemeral collections to proceed when needed. Only test
  and validation hosts turn it off (`Directory.Build.targets`), because a
  background collection retires open thread allocation contexts without
  subtracting their unused remainder (up to ~8 KiB) from
  `GC.GetAllocatedBytesForCurrentThread`; a steady frame thread that allocates
  nothing opens no allocation context after warmup and reads zero either way.
- **Default 64-bit regions (`DOTNET_GCUseRegions`), with `ConserveMemory` unset
  (`0`).** On 64-bit .NET, heap regions are the default (4 MiB small-object
  regions and per-allocation large-object regions), so empty regions return to
  the OS or change generation role individually without waiting on the tail of a
  monolithic segment. Burst workspaces live in native `MimallocAllocator`
  (`OwnedBuffer<T>`, `OwnedLongMap<T>`, `SdfMeshStorage`, `SdfProgramStorage`),
  so `ConserveMemory` (1–9) buys nothing and hurts the frame thread: it shrinks
  ephemeral budgets and forces blocking compacting gen2 and LOH collections
  whenever fragmentation crosses `(10 - ConserveMemory) * 10 %`. Explicit LOH
  compaction stays on demand (`host.memory collect`).
- **Runtime-sized gen0 budget (`DOTNET_GCgen0size` unset).** Workstation GC
  keeps the young generation within the CPU's cache hierarchy and adapts its
  budget to survival. Raising `DOTNET_GCgen0size` (which CoreCLR parses as
  **hexadecimal** bytes, such as `DOTNET_GCgen0size=800000` for 8 MiB) never
  replaces removing steady-state allocations: a wider gen0 only delays the pause
  while keeping short-lived background objects alive across a longer window and
  pushing young sweeps past L3. Test a custom `DOTNET_GCgen0size` only if a
  `gc-verbose` trace shows unavoidable cold-bake or startup small-object bursts
  causing back-to-back gen0 pauses with near-zero survival.
- **How a `gc-verbose` trace decides a collector change.** Record an EventPipe
  trace over the exact window under test (post-boot warmup, steady standing +
  suit swap, or cold bake):
  `dotnet-trace collect -p <pid> --profile gc-verbose --duration 00:00:30 -o gc.nettrace`
  (or `puck host allocations --pid <pid> --seconds 30 --output gc.nettrace`,
  which enables `Microsoft-Windows-DotNETRuntime:0x1:5` allocation ticks and GC
  events). Read from the raw `.nettrace`:
  1. `GCSuspendEEBegin_V1` to `GCRestartEEEnd_V1` intervals for true
     stop-the-world pause durations, joined with `GCStart_V2` (`Depth`, `Reason`,
     `Type`: `NonConcurrentGC` vs `BackgroundGC` vs `ForegroundGC`). Blocking
     `Compacting` / `InducedCompacting` gen2 pauses with low live LOH survival
     indicate `ConserveMemory` or forced compaction; `ForegroundGC` inside a
     `BackgroundGC` indicates SOH allocation outrunning background gen2 sweep.
  2. `GCGenerationRange` before and after each collection (`RangeUsedLength`,
     `RangeReservedLength` for gen 0/1/2/LOH) for actual gen0 budget and
     promotion rate.
  3. `AllocationTick` grouped by thread and `AllocationKind` (`Small` vs
     `Large`) via `puck host allocations --trace gc.nettrace` to verify `0`
     ticks on the frame thread in steady play and attribute any remaining worker
     allocation before touching a collector knob.

Sources: workstation vs server GC, background GC and foreground ephemeral
collections ([MS-WKS], [MS-GC]); 64-bit regions, `System.GC.ConserveMemory` and
hexadecimal `DOTNET_GCgen0size` configuration ([MS-GCCFG], [BOTR-GC]).

## Lay hot data out for the loop that reads it

The walk decides the layout: the fields a hot loop reads sit together and in
the order it reads them, and what it never reads lives elsewhere.

- **Arrays of structs over graphs of objects.** The irradiance scene's hierarchy
  is a `Node[]` of 28-byte structs whose two children sit side by side
  ([`SdfMeshIrradianceScene.Node`](../../../../src/Puck.SdfVm/SdfMeshIrradianceScene.cs)),
  walked with a fixed `stackalloc` stack under `[SkipLocalsInit]` (`SdfMeshIrradianceScene.Walk`), so a
  slab test of both children touches adjacent memory and no object headers.
- **Split by field when loops read different fields.** The hierarchy build keeps
  bounds and centroids in separate arrays (`m_lows`, `m_highs`, `m_centroids` in `SdfMeshIrradianceScene.Hierarchy`); `SdfMesh` keeps positions, normals, indices and materials apart
  ([`SdfMesh.Held`](../../../../src/Puck.SdfVm/SdfMesh.Restore.cs): `Positions`, `Normals`, `Indices`), so the trace
  copies only the traced level's positions and indices, the vertices that level reaches,
  and the mesh's own planes go once read (a large world's resident meshes run to
  most of a gigabyte).
- **Keep cold state off the hot path.** A step captures a 46-field
  [`WorldBodyIntegrationResidue`](../../../../src/Puck.World.Server/WorldBodyIntegrationResidue.cs) plus transfer state for every body every step
  ([`WorldBody.CaptureMotion`](../../../../src/Puck.World.Server/WorldBody.SweepRefusal.cs)),
  read only when a sweep is refused; that capture is 7 to 8 % of a rigid body's
  advance (open below).

Sources: a cache line is 64 bytes on current x86, and sequential access within
lines is what the prefetchers reward ([INTEL-OPT], [DREPPER]); Toub and
co-authors measure row-major against column-major traversal at almost 2× on the
same array ([TOUB-FS]).

## Copy less

A struct copy costs its size every time, and a large struct passed or returned
by value, captured into a snapshot or copied out of a collection repeats it.

- **In Puck.** The irradiance trace (`SdfMeshIrradiance`) fills a probe's
  fields and builds one record, rather than copying the record once per
  neighbour bit (up to 26 a probe), which dominated a cold walk's allocation.
- **Fewer, larger commands is the same rule on the GPU's recorder.** The
  previous mesh table's history copy records a device-side `CopyBuffer` per
  changed range ([`SdfWorldTables.CopyMeshHistory`](../../../../src/Puck.SdfVm/SdfWorldTables.Motion.cs)),
  not a span copy on the CPU. It holds whole draw records at the mesh region's
  stride, so the changed draws record one command per run instead of one
  64-byte command per moving draw. The GPU's own coalescing is a separate rule
  ([gpu-cost](../../rendering/references/gpu-cost.md#coalesce-memory-access)).
- **Read in place.** Pass a large struct by `in` or `ref readonly`, keep it
  `readonly` so the compiler makes no defensive copy, and iterate with
  `ref readonly var x = ref array[i]` as the scene walk does
  (`SdfMeshIrradianceScene.Walk`).

Sources: Microsoft's design guidelines advise a struct only under 16 bytes
([MS-STRUCT]), while its performance guidance keeps larger structs and avoids
their copies with `in`, `ref readonly` and `readonly struct` ([MS-REFS]); the two
disagree on size, and Puck follows the second: large value records are fine
where they are read in place.

## Zero only what you read

The runtime zeroes every new array and, without `[SkipLocalsInit]`, every
`stackalloc` and local. A buffer written before it is read pays that fill for
nothing.

- **Done right.** `WireArgs.Tail` marks itself `[SkipLocalsInit]` because its
  scratch is written before it is read ([`WireArgs.Tail`](../../../../src/Puck.Commands/WireArgs.cs)).
  Both it and `BatchInverseKernel` size their `stackalloc` to the
  request, not the threshold; `BatchInverseKernel`'s assembly has no
  `SkipLocalsInit`, so the sizing also keeps it from zeroing the unused part
  ([`BatchInverseKernel.Invert`](../../../../src/Puck.Maths/FiniteFields/BatchInverseKernel.cs)).
- **Budget the stack.** A `stackalloc` takes a constant cap or a length checked
  against a threshold, with an `ArrayPool` or heap fallback above it
  (`BatchInverseKernel`, `WireArgs.Tail`, `DirectXDebugLabel`'s 64-word cap);
  never one in a loop.
- **Zeroed arrays you overwrite** can come from `GC.AllocateUninitializedArray<T>`
  when the array is large and written whole before any read; check the allocation
  is the cost first.
- **Never read what you did not write.** Memory that skipped its fill (a rented
  array, `preserve: false` growth, an uninitialized array, a `[SkipLocalsInit]`
  local, a native block) holds an earlier owner's bytes; on a value path that is
  a determinism defect. Name the call that writes every element a reader
  reaches, or clear the buffer first: `FieldLattice.TryFillFromDraw` hands a
  draw its own scratch cleared, so the paint never reads a stale element
  ([`FieldLattice`](../../../../src/Puck.Physics/Fields/FieldLattice.cs)).

Sources: `stackalloc` memory limits, the threshold-and-fallback pattern and
avoiding it in loops ([MS-STACKALLOC], analyzer [CA2014]); a large array's
allocation cost is dominated by clearing it ([MS-LOH]), and skipping the fill
pays only for arrays of several kilobytes or more ([MS-UNINIT],
[MS-SKIPLOCALS]).

## A scan per item is a quadratic

A linear search inside a per-item or per-frame loop costs items × list. On a
per-frame path, index it, latch its position, or keep a cursor that moves one
way.

- **In Puck.** `SdfMeshPathBake.Pending` keeps a done-through cursor rather than
  touching every group on each footprint call
  ([`SdfMeshPathBake.Pending`](../../../../src/Puck.SdfVm/SdfMeshPathBake.cs));
  `BindScreens` uses the window's index as its latched order rather than
  searching a list for each routed window.
- **Compare once.** A region's write already compares its bytes with the host
  copy, so the tables' cadence signatures fold the revision that comparison
  moves (`GpuRegion.ContentRevision`) instead of hashing the same bytes again
  ([`SdfWorldTables.UpdateTablesSignature`](../../../../src/Puck.SdfVm/SdfWorldTables.Cadence.cs)).
- **A short fixed scan is not the quadratic.** The cost is items × a list that
  grows with the world; a scan over a few entries that never grow beats sorting
  or hashing them (dotnet/aspnetcore#70209 skips the sort at eight keys or
  fewer). Measure N before replacing a scan with a set: `Dress`'s
  `MeshAssetSlots` scan grows with the world
  ([frame time](../../../../docs/plans/open-items.md#other-frame-time-findings)).

## Touch the bytes once

Memory bandwidth bounds a loop that streams more than the caches hold: a large
world's mesh region runs to gigabytes; its published bake payloads use native
storage through the host's `IAllocator`.

- **In Puck.** A layout that moves placed meshes when one lands rewrites the
  whole region at each landing, and relocating every mesh to grow the draw
  reserve rewrites it in one frame. The arena leaves placed meshes standing and writes only
  what moved ([mesh bake](../../rendering/references/mesh-bake.md#the-mesh-region)).
- **Write from the source, keep no shadow copy** of a large table: the mesh
  region's flush writes from the `SdfMesh` arrays
  ([`SdfMeshRegionStore.MeshWords`](../../../../src/Puck.SdfVm/SdfWorldTables.MeshRegion.cs)), and the landing packs
  them on a worker straight from those arrays.

Sources: bandwidth and the cost of streaming past the last-level cache
([DREPPER], [INTEL-OPT]).

## Owned storage and byte admission

`Puck.Hosting.Jobs.MemoryAccount.Shared` is the process's byte authority, for
host memory and device memory alike: what a pool holds and has promised stays
under its limit through every admission (`MemoryAccount.Owner.TryReserve`,
`MemoryAccount.DeviceReservation.TryReserve`, and the device ledger's grant
before each native allocation, `GpuDeviceMemoryWork.TryAdmit`). An owner
reserves its simultaneous peak before admission; unused promises are
`reserved`, not allocated memory. A bake group whose reservation does not fit
while others of its bake are admitted waits (`[sdf.mesh-bake] deferred`),
holding its place so no group behind it is admitted first, and a group that
does not fit when nothing of its bake is admitted is admitted anyway as the
process's one forced job (`MemoryAccount.Owner.TryReserveForced`,
`[sdf.mesh-bake] admitted alone`), or waits while another bake holds that
allowance. The allowance paces one step that needs room past the pool's, never
the work behind it: the holder hands it on (`MemoryAccount.Owner.PassForced`)
once its step holds what it needs (a forced admission at once, a forced
refinement once `Prepare` narrows its peak), keeping its reservation. The part
of a passed reservation past the room joins one passed total
(`MemoryAdmissionReading.Passed`, `forced-passed=` on `host.memory`), excused from
pressure like the forced job and never past the largest forced grant among the
passed owners and the holder's: a pass that would exceed it waits, the holder
keeping the allowance. Work that finishes an admitted group comes before
starting one: no group is admitted while a refinement waits for room
(`[sdf.mesh-bake] refinement deferred`); and a take offers an
admitted group's lattice first within its view class, though never ahead of a
lattice the frame owes, taking no starting group's once an admitted one in view
or owed finds no readback room. A bake's readback reserves its whole window
(`SdfMeshPathBake.ReadbackBytes`) within the room (or as the forced job, handed
on at once) before its take admits any group, and holds it while any group's
admission holds it or any answer is in flight, letting it go exactly when
neither remains (`SdfMeshPathBake.PromiseReadback`, the bake's `GroupTally`), so
admitted groups never hold the room their answers need. The forced job still leaves the machine
its floor (`MemoryAccount.FitsMachine`:
nothing while the system signals low memory, nothing past its free physical
memory less the headroom), so on a machine with little free memory a bake
admits fewer groups at a time rather than exhausting it, and settles as memory
comes back. Transient scratch that a cache's read needs (a mesh store entry and
its expanded planes) reserves through `MemoryAccount.Owner.TryReserveWithin`:
admitted with room or as the forced job, and otherwise after a bounded wait,
past which the read is a miss. Device storage states a class (`MemoryClass`): elastic and workspace
storage is refused when its pool is full, and fixed storage is admitted past
the limit and counted, so a full device coarsens detail before it ends a
World. A
group also waits while the bake pool's queue holds a round of every worker's
stages (`Backlogged`): admitted beyond that, it would only hold its lattice in
the queue. A group's admission reserves its final lattice and what planning its
refinement holds (`SdfMeshPathBake.AdmissionPeakOf`, `SdfSampledLattice.PlanBytes`),
and only while the room left still holds its lattice's share of its refinement
and a readback window (`MemoryAccount.Owner.TryReserve(long, long)`'s `spare`).
The last slab's answer plans the refinement (`SdfSampledLattice.Plan`), which
counts the fine samples it will measure before any storage for them exists; the
group narrows to what it holds, and the refinement's door reserves the lattice
and that count, never the bound (`SdfSampledLattice.FineSampleBound`), then
narrows to the measured count once the refinement names it. Only charged
storage counts: the mesh library's retained meshes are charged once as cached
bytes, and the library evicts by those charges (`SdfMesh.StorageBytes`); no
unused allowance is reserved. The machine's free physical memory is read once a
frame outside the account and passed in, as an observation that paces; the
account leaves failure/allocator headroom and never promises that another
process or a driver cannot consume memory. Its categories cover participating
owners, while the managed heap and process readings still expose unmigrated
storage.

The host injects `MimallocAllocator` through `IAllocator`; the accounting owner
stores byte totals, never addresses or buffer registry entries. `OwnedBuffer<T>`
keeps capacity and logical length for reference-free storage, always in native
memory. Growth reallocates the block, which the allocator may extend in place,
and the owner is charged for the overlap while both sizes stand. Every borrowed
span or memory slice ends before growth, reset or disposal. A buffer that names
no allocator takes the process's (`ProcessAllocator.Current`: the host's once
it reads `Puck.Memory.Allocator`, the system heap in a tool or a test);
published World bake payloads, lattice planes, lattice indices, point
workspaces and the lattice's point rounds use the injected
native allocator, charged to the group that owns them. The readback copy of each
completed batch, which its answers read in place, is charged to its bake's
readback owner inside a standing reservation the take admits batches against
(`SdfMeshPathBake.ReadbackBytes`), so an answer never waits for room the
admitted groups hold. The irradiance worker's small batch scratch (relight
input and origins, update words) is grow-only managed storage that only the
worker task touches, and a GPU job reads it before its submit returns; its
large scratch (a batch's answer words and saved hits, and the probe service's
part answers) is native buffers, the batch's freed when the batch ends. A caller that overwrites every
entry grows a buffer with `Resize(..., preserve: false)`, which copies nothing.
Mesh-store decode scratch follows the same scope (`SdfMeshStoreDecoder.TryDecode`):
the entry's bytes and the expanded bytes live in accounted `OwnedBuffer<byte>`s
until parsing ends, and each plane is decoded into the storage the mesh keeps
(`SdfMeshStorage`: a host's native blocks, or arrays offline), so a load allocates
no managed copy. Do not put large, burst-only payloads
in `ArrayPool.Shared`: parallel loading can leave one large buffer per bucket
on each worker after the load ends. Attribute the pool's retained arrays before
and after collection, rather than treating every returned buffer as freed.
Reference-bearing contour roots stay managed under their existing ownership.
`SdfSampledLattice.Refine` fills the group's owned fine-sample indexes directly,
using admission's exact distinct-sample count; no worker retains a second copy.

Storage several holders read across threads is freed by its last claim, counted by
`ClaimCount` (`Puck.Abstractions.Memory`), never by a hand-written interlocked counter.
A composed program built with an `SdfProgramStorage` keeps its words, appearance section
and instructions natively; every holder that reads them after the call that handed the
program over (the composition, every `SdfFrame.Writer`, the tables, the bake) takes its
claim at one door, `SdfProgram.Exchange`, and its owner releases it at its end; a reference
kept for identity takes none. A large `PublishArena` of plain values takes an allocator and
is disposed by its owner after the reader epochs hand it back.

`SdfMesh.Storage` owns each published mesh's blocks. Cache, residency, dressed
frame, upload arena and GI scene claims are specific to that resource; the last
claim frees its storage. Material variants share geometry and allocate only
remapped materials. A chunked mesh's chunks are views of its joined vertex and
triangle attributes, stored once (`SdfMeshChunks.Join`, `NativeCopy`); each
chunk keeps its own indices and levels. A claim takes the account's lock only
when it moves its storage between live and cached, and the draw and region
claim sets claim only the meshes entering their list and release only those
leaving it (`SdfMeshClaims.Update`). A group hands its final lattice to the running contour
stage, clearing `Final` before crease/material answers can arrive. Retirement
drops queued stages, joins running borrowers and frees their owned workspaces;
no finalizer recovers an abandoned owner. `host.memory collect` also drops idle
upload-source and retained-GI claims; an in-flight scene reader retains its
storage until its claim ends.

Allocator readings come from mimalloc 3.3's
[`mi_stats_get_json`](https://github.com/microsoft/mimalloc/blob/v3.3.0/src/stats.c)
(`committed.current`, `reserved.current`), rather than treating
[`mi_process_info`](https://microsoft.github.io/mimalloc/group__stats.html)
as allocator payload accounting. Address-space reservation, committed pages,
logical payload charges and process working set are different readings and are
not added together. Allocator commit includes its own metadata and slack;
managed metadata charged by the library is its material-remapping vectors.

mimalloc gives a freed range back a delay after the free (its `purge_delay`, a
second), and only when a later free or collection finds the delay passed, so
the frees that end a burst stay committed until something else frees.
`MimallocAllocator`'s owner thread runs an unforced `mi_collect` every
`MimallocAllocator.PurgePeriod` to carry those purges out off the working
threads, and sets `page_commit_on_demand` so a size class's page (512 KiB or
4 MiB) commits as its blocks are used rather than whole. A thread's emptied pages
go back to the arenas only on that thread, so a job-pool worker going idle returns
its own (`MemoryAccount.ReturnThreadMemory`, an unforced collection of the calling
thread's heap, `IAllocatorStatistics.ReturnThreadPages`), as the bake's workers
do. Its option indices
are the 3.3 header's and are set only on that minor version: a new library
build rereads them (`mi_option_get` by index against the header) before the
guard moves. Native slack that remains after this is live blocks pinning
mostly empty pages, which a heap of their own for long-lived stores would
address, not more collecting.

## Give each worker its own lines

Threads that write the same cache line serialize on it, whether they share a
variable (true sharing) or neighbouring ones (false sharing). Parallel work
writes per-worker state and merges once.

- **Explicit owners.** `MeshCpuBake` gives each worker its own evaluator through
  `localInit` ([`MeshCpuBake.Answer`](../../../../src/Puck.Cli.Worlds/Mesh/MeshCpuBake.cs));
  the bake's groups own their refinement indexes, borrowed exclusively by their
  running stage ([`SdfSampledLattice.Refine`](../../../../src/Puck.SignedDistance/Baking/SdfSampledLattice.cs)).
  The field evaluator's existing `[ThreadStatic]` walk scratch
  ([`SdfFieldEvaluator.PointReachScratch`](../../../../src/Puck.SignedDistance/Queries/SdfFieldEvaluator.PointWalk.cs))
  is a migration in the job-system memo, not a model for new scratch.
- **Shared counters** (`Interlocked` on one field from every worker) are the
  shape to look for. The ones on hot-looking paths today are per read or per
  node pair (`SdfMeshStore.TryReadEntry`, `SdfMeshIrradianceScene.Hierarchy`'s node allocation) and
  unmeasured; read IPC and misses with `AMDuProfPcm` on a pinned harness before
  padding anything.
- **Once a measurement justifies padding, lay counters out as named fields
  grouped by the operation that updates them.** Counters one operation updates
  together stay together, as the four fields `SdfMeshStore.TryReadEntry` adds
  to on each read are. Unrelated groups (one event's counters and another's) go
  on separate lines, and the padding between them is memory spent on purpose. A
  `long[]` of counters is the shape to avoid: its header and length share a
  line with the first counters, and every access loads the length for a bounds
  check. The runtime made exactly this change to `MemoryCache`'s counters
  ([.NET 11 post](https://devblogs.microsoft.com/dotnet/performance-improvements-in-net-11/),
  Diagnostics; dotnet/runtime#131470). Per-slot interlocked state held in an
  array (`PublishArena`, `LatestSlotPublication`) has the array shape and is
  equally unmeasured.

Sources: definition, detection by cache-miss counters and the per-thread fix
([TOUB-FS], [INTEL-OPT]).

## Branches in hot loops

A branch the predictor misses costs a pipeline refill; a select the JIT turns
into a conditional move cannot mispredict. RyuJIT if-converts a select only outside
loops ([jit-and-codegen](jit-and-codegen.md#11-codegen-facts-the-repository-relies-on-in-net-11)),
so an in-loop `cmov` needs a `NoInlining` leaf.

- **In Puck.** The exact Lucas ladder's final subtraction is a `NoInlining`
  `cmp`/`cmovb` leaf, chosen by AMDuProfPcm cycle and IPC counts; a ternary in
  the loop cost far more
  ([prime kernels](../../maths-usage/references/prime-kernels.md)).
- Do not restructure branch order for layout; the JIT's block layout already
  does ([jit-and-codegen](jit-and-codegen.md#8-block-layout--pgo-plumbing)).
  Change a branch only with an IPC or cycle count beside it.

Sources: misprediction cost and conditional moves ([INTEL-OPT], [FOG-UARCH]).

## Puck's open cases

Each is a rule above that Puck breaks today; the packet holds the work.

- **Young objects in old containers.** The server's `StateCell`,
  `WorldStateRow`, `UpsertStateRow` and their strings and the state journal set
  the gen0 pause ([simulation tick](../../../../docs/plans/open-items.md#engine-job-system)).
- **A cold bake allocates.** Its collections pause the frame on both backends,
  longer on Vulkan
  ([cold bake](../../../../docs/plans/open-items.md#bake-proportional-to-change),
  [parity](../../../../docs/plans/open-items.md#vulkan-regressions-and-gpu-robustness)).
- **A glass resize allocates;** the resizes on a painting approach end in a
  gen2 ([simulation tick](../../../../docs/plans/open-items.md#engine-job-system)).
- **Eager cold capture.** `WorldBody.CaptureMotion` zero-fills and fills the
  refusal snapshot on every rigid advance
  ([simulation tick](../../../../docs/plans/open-items.md#engine-job-system)).
- **Linear scans per body.** `SdfMeshPathBake.IrradiancePending` walks every
  group each frame once the bake has settled
  ([frame time](../../../../docs/plans/open-items.md#engine-job-system)).

## Sources

- [MS-GC] Microsoft Learn, [Fundamentals of garbage collection](https://learn.microsoft.com/en-us/dotnet/standard/garbage-collection/fundamentals).
- [MS-LOH] Microsoft Learn, [The large object heap on Windows systems](https://learn.microsoft.com/en-us/dotnet/standard/garbage-collection/large-object-heap).
- [MS-WKS] Microsoft Learn, [Workstation and server garbage collection](https://learn.microsoft.com/en-us/dotnet/standard/garbage-collection/workstation-server-gc).
- [MS-GCCFG] Microsoft Learn, [Runtime configuration options for garbage collection](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collection).
- [BOTR-GC] .NET runtime, Book of the Runtime: [Garbage collection design](https://github.com/dotnet/runtime/blob/main/docs/design/coreclr/botr/garbage-collection.md) (cards set by JIT helpers on assignment, read by ephemeral collections).
- [MEMDOC] Maoni Stephens, [.NET memory performance analysis](https://github.com/Maoni0/mem-doc/blob/master/doc/.NETMemoryPerformanceAnalysis.md) (work proportional to survivors; old-generation references and finalization promote).
- [MS-STRUCT] Microsoft Learn, [Choosing between class and struct](https://learn.microsoft.com/en-us/dotnet/standard/design-guidelines/choosing-between-class-and-struct).
- [MS-REFS] Microsoft Learn, [Avoid memory allocations and data copies](https://learn.microsoft.com/en-us/dotnet/csharp/advanced-topics/performance/).
- [MS-STACKALLOC] Microsoft Learn, [stackalloc expression](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/stackalloc); [CA2014] [Do not use stackalloc in loops](https://learn.microsoft.com/en-us/dotnet/fundamentals/code-analysis/quality-rules/ca2014).
- [MS-SKIPLOCALS] Microsoft Learn, [SkipLocalsInitAttribute](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.compilerservices.skiplocalsinitattribute); [MS-UNINIT] [GC.AllocateUninitializedArray](https://learn.microsoft.com/en-us/dotnet/api/system.gc.allocateuninitializedarray).
- [TOUB-FS] Stephen Toub, Igor Ostrovsky and Huseyin Yildiz, [.NET Matters: False Sharing](https://learn.microsoft.com/en-us/archive/msdn-magazine/2008/october/net-matters-false-sharing), MSDN Magazine.
- [INTEL-OPT] Intel, [Intel 64 and IA-32 Architectures Optimization Reference Manual](https://www.intel.com/content/www/us/en/developer/articles/technical/intel-sdm.html).
- [DREPPER] Ulrich Drepper, [What Every Programmer Should Know About Memory](https://people.freebsd.org/~lstewart/articles/cpumemory.pdf).
- [FOG-UARCH] Agner Fog, [The microarchitecture of Intel, AMD and VIA CPUs](https://www.agner.org/optimize/microarchitecture.pdf).
