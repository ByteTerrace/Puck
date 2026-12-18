# Puck vNext core: a design

Claude (Opus 5.5), branch `vnext-core-claude`, 2026-12-18. Answers the brief's twelve questions. **Measured** marks a
probe's result (`design/probes/<name>/RESULTS.md`); **read** cites the old Puck as `path:line`; anything else is design.

## 0. The design on one page

- **Everything that runs is a world.** A world is an identity, an authority lease, a plan, one state arena and one
  input stream. The node's scheduler is a plan with an arena too, so it updates the same way.
- **One input record per world per tick** (`TickInput`): device commands, deliveries from other worlds, and plan
  switches. It is the unit of replay, replication, catch-up and transfer. Anything crossing a world boundary becomes a
  recorded input, so no state depends on scheduling.
- **One ABI on Windows and Linux**, so one image per module serves both and simulation runs identical bytes everywhere.
  Only the `os` module differs.
- **One door to executable memory.** The stub's `map` takes only bytes whose SHA-256 a signed manifest names.
- **Composed once, by the compiler.** A *plan* fixes bindings, arena offsets, tick order, frame program, budgets and
  migrations. Nodes only map plans and switch between them at tick boundaries.
- **The compiler proves:**
  - determinism, through effects;
  - memory, exactly, because there is no allocation;
  - stack and tick cost, in operations;
  - GPU bounds and race-freedom (barriers are derived);
  - update safety, by diffing layouts.

  Nanoseconds are a measured calibration of the proved operation count, not a proof.

```
OS ─ stub (PE32+/ELF64 written by puckc: fetch, verify, map, start; HostTable) ─ node plan (sched, os, gpu, channel)
                                                                                  ├─ world plan "slice": shape
                                                                                  └─ world plan "player": pilot
```

## 1. Players are worlds — the world

**Is.** A world is a deterministic state machine with an identity, exactly one authority at a time, and typed edges:
*seats* (devices), *ports* (deliveries in), *exports* (values out). A node runs any number of worlds, each in one role:

| Role | What the node does |
|---|---|
| Authority | Sequences the world's `TickInput`s |
| Replica | Applies the authority's stream and reaches the same hash |
| Observer | Receives exports only |

Nothing assumes one world per process or one authority per machine.

```
WorldId   = SHA-256("puck.world.v1" ‖ owner_key[32] ‖ family ‖ nonce[16])     fixed at genesis, survives every update
NodeId    = Ed25519 public key made at install
Lease     = {world, epoch: u32, holder: NodeId, from_tick: u64, sig[64]}         signed by the previous holder (owner at 0)
TickInput = u64 tick | u32 plan (0 = unchanged, else an index into the stream's table of plan hashes) | u16 n, {u16 seat, Cmd}[n] | u16 m, {u16 port, u16 slot, u32 len, bytes}[m]
            little-endian, packed; chain_t = SHA-256(chain_{t-1} ‖ bytes_t) is published beside the state hash
```

**Seeing another world.** A port is typed by the exporter's record layout hash. Before receiver tick *t*, the
receiver's authority writes into `TickInput_t` the newest export the sender has *published*: a whole record from a
completed tick, never a live read. So a remote read is at least one tick old, and exact. This replaces the old
neighbour poses, which arrived as floats converted on arrival, "not yet replay-deterministic across network schedules"
(read: `WorldAdjacencyContactField.cs:32-36`).

**Crossing a body** is a standard module (`std.cross`) over ports:

1. A sends `Offer{token, body: Body@h}`.
2. B reserves and answers `Accept` or `Refuse{reason}`.
3. A removes the body in that tick and sends `Commit`.
4. B activates the body next tick. If B never answers, A sends `Abort` after its deadline in ticks.

The body's epoch rises once per commit. If the two sides' `Body` hashes differ, the port refuses at attach. Every
message is a recorded input on each side, so either side's replay reproduces the crossing. This keeps the old
reserve/commit/epoch idea (read: `src/Puck.World.Server/README.md:1735-1764`) without its separate write-ahead log.

**Authority transfer.**

1. Holder A stops at tick *t*. It publishes its inputs up to *t*, its hash at *t*, and `Lease{epoch+1, B, t+1}` signed
   by A.
2. If B is a replica whose hash matches, no state moves. Otherwise B fetches the snapshot product the handover names.
3. B sequences from *t+1*. Replicas accept streams only from the lease holder.

**Many worlds on one node.**

- Admission: a world is admitted only if its budget fits the node's free pools (§6).
- Threads: worker threads step due worlds. Each world's tick is single-threaded; worlds run in parallel.
- Waves, for reproducible co-located tests: due worlds form a wave, and exports of wave *k* are delivered in wave
  *k+1*, in `WorldId` order. Correctness never depends on this order, because deliveries are recorded.
- Rates: integers that divide 50,400 (read: `src/Puck.Maths/FixedPoint/FixedTickConversion.cs:9-14`).

**Two worlds without a change of shape.** `shape` declares `input steer: Stick` and never learns its source:

```puck
world slice  { rate 60; seat pad: Stick; shape(steer = pad) }                                   -- the slice
world player { rate 60; seat pad: Stick; pilot(steer = pad); export intent: Stick = pilot.out }
world zone   { rate 60; port visitor: Stick from player.intent; shape(steer = visitor) }        -- same module, same tick
```

The Deck holds `player`'s lease and runs `zone` as a replica. The tick rule, the layout, the image and the hash rule are
unchanged.

**Proved.**

- Port types match exports by hash.
- Another world is reachable only through a port.
- Latency is at least one tick by construction, so a zero-latency cycle cannot be written.

`slice.pk:3:30: error W012: 'shape.steer' is a Stick but 'pad' delivers Pad; declare 'seat pad: Stick' or convert in a
module that exports a Stick`.

**Drivers.** 1 directly; 10 through recorded deliveries. **Cost:** every remote read is one tick late; an authority
stores its input streams.

**Slice:** one world, one seat, one module; `TickInput.plan` carries the M2 switch.

## 2. Module

**Is.** The unit of authoring and compilation: a file or directory with imports and exports. Each module compiles to
two products:

- an **image** (code);
- an **interface** (types, signatures, effects, costs).

Other units:

- *Publication* works on products, any bytes named by hash.
- *Hot update* works on plans: a world switches plans, and the plans share most images.

An edit rebuilds one module. If its interface hash is unchanged, nothing that imports it is rebuilt.

```
source_hash = SHA-256 of the module's files sorted by path: (path ‖ 0 ‖ u32 len ‖ bytes)*
compiler_id = SHA-256 of the compiler's product (bootstrap: its deterministic Release output; later its image)
build_key   = SHA-256(source_hash ‖ compiler_id ‖ "x64-puck-v3" ‖ sorted imported interface hashes)
derived index: build_key → (image, interface) locally and on the channel (GET /d/<build_key>): never rebuilt when present
```

**How modules name each other.** By interface. `use std.input (Stick)` resolves through `module.lock` (name →
interface hash). The composer binds each import to an image implementing that interface, which is how `os` has a
Windows image and a Linux one.

**"Composed once."** `puckc compose` runs at publish time and writes a **plan** product:

```
Plan "PKPL" v1: family, rate, budget{cpu, gpu, tick_ops, frame_ops, bake}
  instances[] {name, image, interface, state_off, state_size, layout_hash}
  bindings[]  {instance, slot, target_instance, export_ordinal}          patched into import slots at map time
  schedule[]  instance order (§4) · seats[], ports[], exports[] {name, layout hash}
  present     {(instance, offset, size)*}  · frame (§5) · migrations[] {from layout_hash → copy program | migrate export}
```

**Declared costs compose by sum.** Each export carries `{ops_max, stack_max}`, and each module carries
`{state_bytes, gpu_bytes}`. A plan's tick cost is the schedule's sum, and its stack the call graph's maximum.

There is no glue. A call between modules is one indirect call through a patched slot. **Measured:** 1.25 against 1.08 ns
direct on Windows; 1.12 against 1.11 ns in WSL (`map-call`).

**Proved.** Every import is bound once, to an equal interface hash. There are no duplicate exports and no unbound
imports.

`slice.pk:4:3: error M031: 'shape' imports std.input@5b1e… but the plan binds std.input@c07a…; run 'puckc lock update
std.input' or pin the older interface in module.lock`.

**Drivers.** 2 directly (typed, no glue); 5 (`build_key`); 3 (the plan is what swaps). **Cost:** no inlining across
modules. It can return later as a composer pass that fuses a plan's hot images.

**Slice:** `shape`, `std.fixed`, `std.input`, plus the node's `sched`, `gpu` and `os.win`/`os.linux`.

## 3. State

**Is.** All mutable simulation data lives in one **arena** per world: a 64-byte-aligned block holding each instance's
state block at the offset the plan gives it.

- Images have no mutable globals, so swapping code never moves data.
- State holds only values and handles. There are no pointers and no code addresses, so state is position-independent,
  and it can be hashed and copied as plain bytes.

```
sizes   bool/u8/i8 1 · i16/u16/snorm16 2 · i32/u32/fixed32 (Q16.16) 4 · i64/u64/fixed (Q48.16) 8 · vec2<fixed> 16
        handle<T> 8 (u32 index, u32 generation) · stream 16 (PCG32 state, inc) · [T; N] N×size
        pool<T, N> = {u32 live, u32 free_head, u32 gen[N], T slot[N]}, freed slots zeroed
layout  declaration order, natural alignment, explicit zero padding; descriptor (path, type, offset, size, default)* in
        the image's meta; layout_hash = SHA-256(descriptor). Versions are layout hashes; nobody numbers them
hash t  SHA-256(plan.layout_hash ‖ u64 t ‖ block_hash[0..n]); block_hash[i] = SHA-256(the block's bytes), recomputed
        only for blocks tick t may write (known from effects), so cost follows what a tick writes
```

**Equal on Windows and Linux** because:

- the same image runs on both (one ABI, §8);
- simulation is integer and fixed-point;
- everything is little-endian;
- padding and freed slots are zero by construction;
- no pointers are stored.

**Measured:** SHA-256 runs at 2.2 GB/s with SHA extensions (`hash-choice`).

**GPU.** Simulation never lives there. The GPU holds presentation state derived from snapshots, plus assets. It need not
be deterministic, because effects forbid any flow from `present` or `gpu` back into `sim`. Commands are quantized at the
seat and recorded: they are inputs, not computations. A deterministic `gpu sim` subset (integer only, no
order-dependent atomics or subgroup reductions) is an open question, not a slice need (§d).

**Presentation without tearing.** After each tick the scheduler copies the plan's `present` fields into a
triple-buffered block `{u64 tick, bytes}` and publishes its index with a release store. The `present` fields are
exactly those some `shown(...)` reads. The frame interpolates the newest two consecutive snapshots.

**Proved.**

- Every field has a default.
- No reference or function value can be stored in state.
- Indices are in range (§9).
- `pool[h]` yields an option that must be matched.

`shape.pk:9:3: error S020: state field 'target' is a reference ('&Body'); state holds values and handles only. Store
'handle<Body>' and read it with 'bodies[target]'`.

**Drivers.**

- 10: byte-identical state. **Cost:** hashing what each tick writes.
- 3: layouts are known before and after an update.
- 9: arenas are sized at compose time. **Cost:** a full pool refuses an insert; raising its capacity is a hot update,
  not runtime growth.

**Slice:** `shape {pos: vec2, vel: vec2}`, 32 bytes, plus a present block for `pos`.

## 4. Tick rule

**Is.** A module's `tick` block: a `sim` function.

- **It reads:** its bound inputs (the `TickInput`), its own state, and the state views other instances export.
- **It writes:** its own state and its exports.
- **It may not:**
  - use floats;
  - read the clock;
  - do I/O;
  - allocate;
  - loop without a static bound;
  - recurse;
  - write another module's state;
  - call `present`, `gpu` or `node` code.

```
engine sees  tick(self: *u8 /*rdi*/, env: *TickEnv /*rsi*/) -> void     Puck ABI (§8)
TickEnv      {input: *TickInput, reads: *u8[k] in import order, out: *u8}
fixed        Q48.16 in i64 (default), Q16.16; + − wrap; × ÷ round to nearest, ties to even (the old rule, read:
             src/Puck.Maths/FixedPoint/README.md:45-60); a divisor must be proved non-zero
streams      'stream' fields, PCG32-XSH-RR, seeded at genesis from SHA-256(WorldId ‖ instance ‖ field path)
seats        Stick = {x: snorm16, y: snorm16, buttons: u16}, quantized by 'os' at the tick boundary;
             snorm16 is Q0.15, so Stick.dir is exact in Q48.16
```

**Ordering among modules.**

- The schedule is the topological order of "reads the export of", with ties broken by instance name.
- A read sees this tick's value. `prev x` reads last tick's value from a shadow copy the compiler keeps as state.
- A cycle is refused.

This replaces the old document order, which "the engine always keeps" even when hazards were found (read:
`docs/reference/state/analysis.md:69-95`), and the order of import tiers (read: `worlds/README.md:180-184`).

`slice.pk:5:1: error T040: 'steer' reads 'shape.pos' and 'shape' reads 'steer.heading' in the same tick, a cycle; make
one read last tick's value: write 'prev shape.pos' in 'steer'`.

**Proved.**

- No float or clock reaches `sim`.
- `sim` calls only `sim` or pure integer and fixed-point code.
- Every loop has a static bound (`for i in 0..N`; `while … bound N`), which gives `ops_max`.
- Nothing recurses, which gives `stack_max`.

`shape.pk:16:13: error T101: 'dt' is an f32, and a tick may not use floats: simulation must give the same bits on every
machine. Write 'dt: fixed = 0.016', or move this into a 'pass'`.

**Drivers.** 10 by type, not by test sampling; 2 (order is derived, not authored); 11 (bounded ticks). **Cost:**
authors write loop bounds, and recursion is out.

**Slice:** `shape.tick` steers `vel` by the stick and moves `pos` (§9).

## 5. Pass

**Is.** A unit of frame work declared by a module:

- its kind (graphics, compute or transfer);
- the resources it reads and writes;
- a `push` block;
- `vertex`/`fragment`/`compute` functions.

The composer turns a plan's passes into a **frame program** once per plan: ordered passes, barriers and layout
transitions derived from each resource's last writer and next reader, transients aliased by lifetime, descriptor and
push layouts, and pipelines. The frame is a straight line: acquire, record the program, submit, present. This keeps the
old engine's static barriers computed at install (read: `src/Puck.Shaders/Pipeline/ShaderPipelineAccess.cs:127-155`).

**One language for CPU and GPU, placed by effect** (the composer applies the rule):

| Effect | Runs on |
|---|---|
| `sim` | Always the CPU |
| `present` | The frame thread, bounded |
| `vertex`, `fragment`, `compute` | GPU, as SPIR-V |
| Pure, stateless functions | Whichever side calls them, emitted from one PIR |

Later, the composer moves a `present` `for each` to a compute pass when `count × ops_per_element` exceeds the device's
calibrated threshold and its inputs are GPU-resident.

**The GPU subset bans what real drivers broke** (read: `docs/upstream/nvidia-vulkan-spirv-defects.md`):
- SPIR-V function calls: all calls are inlined, because a real call lost the device on NVIDIA;
- dynamically indexed local arrays, which spill;
- `OpSRem`, which is lowered to an unsigned form.

```puck
pass draw: graphics(screen, clear = (0.05, 0.05, 0.08, 1)) {
  push { at: f32x2 = shown(pos), size: f32 = 0.1, color: f32x4 = (1, 0.6, 0.1, 1) }  -- one layout for the CPU struct
  vertex(i: vertex_index) -> position { … }                                           -- and SPIR-V Offset decorations
  fragment -> color0 { color }
  draw 3
}
-- resources: 'image hdr: rgba16f[screen.w, screen.h]', 'buffer bodies: [Pose; 4096]'; access 'reads hdr', 'writes bodies'
-- engine sees: frame_run(gpu: *GpuCtx, program: *FrameProgram, snaps: *Snapshots, alpha: f32)
```

**Proved.** No validation layers are needed at run time.

- **Bounds:** indices carry ranges. A buffer sized at run time carries its length in its descriptor, and the compiler
  emits a guard where it cannot prove the index; an out-of-range Vulkan read can lose the device (read:
  `.claude/skills/rendering/references/shader-hazards.md:23`).
- **Barriers:** derived, so nobody writes or forgets one.
- **Races:** compute writes only at the invocation's own index, or through atomics.
- **Defined behaviour:** definite assignment, and no division by zero.

`draw.pk:12:14: error G021: 'bodies[i]' may read past the end: 'i' is in 0..=4096 and 'bodies' has 4096 elements; index
inside 'if i < 4096 { … }', or declare 'bodies: [Pose; 4097]'`.

**The frame thread may:**
- acquire;
- read snapshots;
- write the push and uniform ring (bounded);
- record and submit;
- present;
- *poll* timeline semaphores.

It never waits on background work, creates pipelines or allocates. Background GPU work records on worker threads and
submits to a transfer or compute queue where one exists. The frame uses the newest version whose timeline has passed.
This fixes the old design, where background jobs ran "on the device's recording thread, the frame thread" (read:
`src/Puck.SdfVm/SdfGpuWork.cs:11-16`).

**Drivers.** 7 (one language); 11 and M7 (the frame does only its passes); 8 (our own SPIR-V, no outside shader
compiler). **Cost:** inlining grows GPU code.

**Measured:** the slice's two shaders take 30 µs to emit and pass `spirv-val --target-env vulkan1.3` (`spirv-emit`).

**Slice:** one graphics pass that clears and draws three vertices.

## 6. Budget

**Is.** A declared bound per world and per node, held by construction:

```puck
budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
```

| What | Covers | Held by |
|---|---|---|
| `cpu` | Arena, present blocks, `prev` shadows, input rings, scratch, and the old and new arena together during a swap | Exact sum |
| `gpu` | Every resource in the frame program at its aliased offset, plus the overlap during a swap | Exact sum |
| `tick` | The schedule's operations | Proved in ops; × the device's measured ns/op |
| `frame` | CPU recording ops (proved), and GPU time | GPU time measured and reported |
| `bake` | Tiles in flight × declared tile bytes | Admitted tile by tile, in view order |

**Proved.** Sums are exact because the language cannot allocate: every capacity is a compile-time constant. Stack is
exact because the call graph is acyclic. Operation counts come from the static loop bounds.

`zone.pk:2:3: error B010: world 'zone' needs 72.0 MiB of cpu but declares 64 MiB: 'crowd.people: pool<Person, 4096>' is
48.0 MiB (12 KiB each). Lower its capacity to 2730, or raise 'budget cpu' to 72 MiB`.

**"No allocation path past the budget," concretely.**

- **At node start,** `host.reserve` commits each pool whole, once:
  - worlds (CPU);
  - images (code);
  - scratch, which also sizes worker stacks from the proved stack bound;
  - GPU, as one `vkAllocateMemory` per memory type.
- **After start,** no path reaches `VirtualAlloc`, `mmap` or `vkAllocateMemory`:
  - the stub clears `reserve` from the HostTable;
  - the language has no allocation primitive;
  - plan admission sub-allocates from the pools, or refuses the plan.
- **Outside the proof,** listed for M6 and measured as a separate line for M3: the driver, the loader and the window
  system.

**Drivers.** 9 directly, against the old bake that asked for 22.9 GB under an 8.6 GB cap (read: lead's
`assumptions.md`); 11. **Cost:** capacities must be chosen, and ns/op calibration can drift with the Deck's shared power
budget (§d).

**Slice:** the budget above; `puckc` prints the slice's bound before the slice runs (M3).

## 7. Hot update

**What may change:** everything a plan holds: constants, code, shaders, layouts, the module graph, ports (compatible
types), and budgets within the pools. A larger node pool takes effect at the next start. **The swap point** is the boundary before the tick whose `TickInput.plan` names B.
Every machine running that world switches at that tick, because the switch is part of the authority's recorded stream.
A machine running its own instance switches at its own next boundary.

**On each node:**

1. *Prepare, on a worker.* The stub fetches, verifies and maps B's images, which nothing runs yet. A worker creates B's
   pipelines, and the node checks that B carries a migration from A's `layout_hash`.
2. *Choose the tick.* The authority picks T: once every registered replica reports ready, or at a deadline. It writes
   `plan = B` into `TickInput_T`. A replica that is not ready stalls; it never diverges.
3. *Migrate.* At T's boundary the node takes a fresh arena from the pool and runs the migration from A's arena into it,
   including the data-dependent checks. On refusal or failure the new arena is dropped and A keeps running: A's arena
   was never written. The reason is published.
4. *Switch the frame.* The frame takes B's program at the first frame whose newest snapshot is at tick T or later.
   A's GPU objects are freed after the timeline passes A's last frame, so in-flight work is never waited on.
5. *Unload.* A's images are unmapped once no plan names them and every thread has crossed a boundary (§8).

**Derived migrations** (a diff of the two descriptors, path by path):

| Change | Result |
|---|---|
| Unchanged, moved or reordered field | Byte copy |
| Added field | Its declared default |
| Removed field | Dropped and listed in the report |
| `pos: vec2 = (0,0) from position` | Copied under the new name |
| `i32→i64`, `fixed32→fixed`, `[T;N]→[T;M>N]`, `pool<T,N>→pool<T,M>N>` | Exact widening; new slots zeroed |
| `pool<T,N>→pool<T,M<N>` | Allowed only if no live slot has index ≥ M at T; otherwise refused at T |
| Narrowing, fixed→int, enum members changed | Refused unless a `migrate` covers it |

An authored `migrate { pos = round(old.pos) }` is a `sim` function. It is checked for totality (every field assigned or
defaulted), for determinism and for cost. It runs at T everywhere, so hashes stay equal.

**The refusal's wording**, at compile time:

```
update refused for world 'slice': 'shape.pos' changes from vec2<fixed> to vec2<i32>; converting fixed to an integer
drops the fraction, so the compiler cannot derive it. Keep the type, or add to module 'shape':
    migrate { pos = round(old.pos) }
The running version is unchanged.
```

At T, a refusal names the data: `pool 'people' would shrink to 512 but slot 731 is live at tick 4120`.

**Rollback.** A refused or failed update leaves nothing to undo. To undo a successful one, publish a release whose plan
is A again: an ordinary forward switch, with a derived migration. A's images are still in every CAS.

**The core updates itself.** The node is a plan: the scheduler, `os`, `gpu` and the channel client, with an arena of its
own (world table, leases, rings). The stub runs:

```
for (;;) { r = node.run(host, node_arena); if (r == SWAP) node = next; }
```

1. `run` returns once every worker is parked in the stub's `park`.
2. The stub migrates the node arena.
3. The stub enters the new node.

World arenas sit in the worlds pool, untouched. OS callbacks (the window procedure, Wayland listeners) enter through
gates the stub owns, which jump through a table, so `os` itself can be swapped.

**Proved.**

- The migration is derived, or authored and checked.
- B fits the pools, including the swap overlap.
- B's ports are compatible with the connected exports.
- No state type holds a code address.

**Drivers.** 3 directly; 10 (the switch is a recorded input, so M2 holds across an update); 4. **Cost:** two arenas
during a swap; a replica that is late stalls; lossy changes need one `migrate` line.

**Slice step 6:** the constant edit (identity copy), the added field (default) and the refused type change (§9).

## 8. Code loader

**Container: our own (`PKM`) for modules; PE32+/ELF64 for the stub only**, because the OS must start the stub. Our own
container gives:

- one format and one ABI on both operating systems, so one image serves both;
- a hash that covers exactly the mapped bytes;
- imports by interface hash and ordinal;
- no OS loader policy (loader lock, `DllMain`, TLS callbacks, file-backed `dlopen`) fighting hot update.

**Measured:** `puckc`'s ancestor in the probe wrote a 1,536-byte PE and an 8,689-byte PIE ELF with no linker. Both print
and reach `vkEnumerateInstanceVersion`: 1.4.363 on Windows, 1.3.275 in WSL (`native-image`).

```
PKM image, little-endian; text and const page-aligned; code RIP-relative only, so no relocations
 0   8 "PUCKIMG\1"      16 32 build_key          80 4/84 4  text offset/size (RX)   96 4 import slot count
 8   4 header 128       48 32 interface hash     88 4/92 4  const offset/size (R)  100 4 imports {iface[32], u32 ord, u32 slot}*
12   4 flags                                    104 4 exports {u32 ord, u32 kind, u32 off, u32 sig}*   108 4/112 4 meta
                                                    (layouts, costs, frame-pointer map, SPIR-V blobs, names)   116 12 zero
each table starts with a u32 count; target baseline x86-64-v3 (AVX2, BMI2, FMA)
```

**`host.map(hash)`, the only door.**

1. Read the bytes from the CAS and check that their SHA-256 equals the hash a verified manifest lists.
2. Take a region from the image pool.
3. Copy text, const and the slot page.
4. Patch each slot with its bound export's address from the plan.
5. Set text RX, const R and the slots R, then call `FlushInstructionCache` on Windows.

No page is ever writable and executable at once. **Measured:** for 64 KiB, 17.4 µs to map and copy plus 2.4 µs to
protect on Windows; 31.4 plus 3.2 µs in WSL (`map-call`).

**Reaching the OS, Vulkan and the window system.** Images import nothing from the OS. The stub's PE imports `kernel32`
and `ws2_32`; its ELF has `PT_INTERP` and `DT_NEEDED libc.so.6`. The stub gives the node:

```
HostTable v1 (Puck ABI pointers; its interface hash first)
  hash[32]; u32 os (1 win, 2 linux); u32 page
  sym(lib, name) -> *void            LoadLibraryA/GetProcAddress or dlopen/dlsym; used by 'os' only
  fetch(hash, *len) -> u32           CAS, else the channel; verified before stored
  map(hash) -> *Image; unmap(*Image); reserve(pool, bytes) -> *u8 (node start only)
  thread(entry, arg, stack); park(); wake(id); now_ns() (scheduling and presentation only); log(p, n); spawn(hash, args)
```

- `os.win` binds `user32` (window), `xinput1_4` (stick) and `vulkan-1`.
- `os.linux` binds `libvulkan.so.1`, `libxcb.so.1` (X11, which also covers XWayland and gamescope), and evdev through
  libc.
- Every Vulkan entry point comes through `vkGet*ProcAddr`, as before (read: `docs/rendering/vulkan.md:181-194`).

**Calling conventions.**

| Boundary | Convention |
|---|---|
| Module ↔ module, engine ↔ module | **Puck ABI:**<br>- integer args in rdi, rsi, rdx, rcx, r8, r9; float args in xmm0–7;<br>- results in rax:rdx and xmm0–1;<br>- callee-saved rbx, rbp, r12–r15; every xmm caller-saved;<br>- rbp always the frame pointer;<br>- rsp 16-aligned at a call;<br>- **no red zone**, because Windows writes below rsp on exception dispatch;<br>- frames under 4 KiB between probes, with thread stacks sized from the proved bound |
| Puck → Windows | A `foreign win64` thunk: rcx, rdx, r8, r9, then the stack, plus 32 bytes of shadow space |
| Windows → Puck (callbacks) | An `export win64` prologue saves rdi, rsi and xmm6–15 |
| Puck ↔ Linux | System V uses the same registers; set al for variadic calls |

**Proved.**

- Images are position-independent: the encoder has no absolute-address forms.
- Every import slot is bound by the plan.
- Each thread entry has a stack bound.
- Foreign calls go through generated thunks, never hand-written ones, and a foreign signature is checked against its
  declaration.

`os.win.pk:40:5: error L012: 'CreateWindowExW' is declared with 12 parameters but called with 11; add the missing
'lpParam: null' argument`.

**Run-time dependencies for M6.**

| OS | Run time |
|---|---|
| Windows | `kernel32`, `ws2_32`, `user32`, `xinput1_4`, `vulkan-1`, and the GPU driver |
| Linux | `ld-linux-x86-64.so.2`, `libc.so.6`, `libvulkan.so.1`, `libxcb.so.1` (with its `libXau`/`libXdmcp`), and the GPU driver |

Building needs the .NET 11 SDK for `puckc`, and nothing else.

**Unloading.** Each thread publishes an epoch at every boundary it crosses. An image retired at epoch E is unmapped
when:

- every thread has published E+1 or later;
- no live plan names it;
- the GPU timeline has passed its last use.

State holds no code addresses, so nothing dangles.

**How the stub is made and released.**

- **Source.** The stub is written in the language: `stub.main`, `std.sha256`, `std.sha512`, `std.ed25519`, `stub.http`,
  `stub.cas`, `stub.map`, `os.min`.
- **Build.** `puckc` builds it for `exe-win64` and `exe-linux-x64` with the .NET SDK alone. That suits the 2060, which
  has no C++ tools; NativeAOT would need a C linker, which SteamOS lacks (read: `docs/reference/cli.md:208-212`).
- **Ed25519.** .NET 11 has none (**measured**, `hash-choice`). The publisher and the stub each implement it, checked
  against RFC 8032's vectors.
- **Release.** The stub ships as the manifest's `stub.win` or `stub.linux`. A stub that sees a newer one:
  1. fetches and verifies it;
  2. runs it once with `--selftest`, which maps the node and returns 0;
  3. renames itself `puck.prev`;
  4. moves the new stub into place (`MoveFileExW` with `MOVEFILE_WRITE_THROUGH`, or `rename(2)`).
- **Recovery.** This closes the old stub's admitted hole, "a bricked stub is unrecoverable in-band" (read:
  `src/Puck.Launcher.Stub/Program.cs:5-7`).

**Drivers.** 8 (no linker, no C runtime, OS libraries only); 5 and 4 (only hashed, signed bytes become code: M5); 3 (a
code swap is a map plus a slot patch). **Cost:** we own the PE/ELF writers; Windows stack walks through our frames need
unwind data registered with `RtlAddFunctionTable` (§d).

**Slice step 1** is exactly this: the stub maps `hello` and calls it.

## 9. The language's semantic core

**Types.**

- Integers: `i8`…`u64`, wrapping, with named `sat` and `checked` forms.
- Fixed point: `fixed` (Q48.16), `fixed32` (Q16.16).
- Normalized: `snorm16`, `unorm16`.
- Floats: `f32` and `f16`, only in `present` and `gpu`.
- `bool`, enums, and fixed-size tagged unions.
- Structs, `[T; N]`, `vec2/3/4<T>`, `pool<T, N>`, `handle<T>`, `stream`.

Literals are typed by context. `0.05` in a tick is the nearest Q48.16 to the exact decimal, rounded at compile time; in
a fragment it is an f32.

**Effects** are inferred from the block, never written:

| Effect | Comes from | Allows |
|---|---|---|
| `sim` | `tick`, `migrate` | Deterministic code that writes its own state only |
| `present` | `pass` bodies, `shown` | Floats, snapshots, frame data |
| `gpu` | `vertex`, `fragment`, `compute` | The SPIR-V subset (§5) |
| `node` | Core modules only | HostTable, raw memory, foreign calls |

`unsafe` needs a module manifest that grants `node`. A function that touches no state is pure and can be called from
any effect its body allows.

**Memory without a collector.**

- There is no heap.
- Locals live on a bounded stack (§6).
- State lives in arenas whose sizes the composer fixes.
- References (`&T`, `&mut T`) are parameters only, never stored or returned, and two `&mut` arguments must name disjoint
  paths. That makes memory safe without lifetimes.
- Bounds come from range analysis over integer intervals. A loop variable has its loop's range, and a comparison
  narrows a range.

**Errors that state the fix.** Each has:

- a code;
- a span;
- the problem in one sentence;
- a fix the tools can apply (`fix: replace 14:9-14:11 with 'fixed'`);
- an example where one helps.

The old diagnostics already composed problem, fix and example (read: `src/Puck.Assets/Documents/DiagnosticText.cs:19`),
but their language server rebuilt quick fixes by parsing names out of the message text (read:
`src/Puck.World.Transpiler/Lsp/PuckLanguageServer.cs:1448-1522`). Here the fix is data.

**The slice's world:**

```puck
-- shape.pk
module shape
use std.fixed (fixed, vec2)
use std.input (Stick)

input steer: Stick

state {
  pos: vec2 = (0, 0)
  vel: vec2 = (0, 0)
}

const accel: fixed = 0.004          -- per tick at full stick
const drag:  fixed = 0.90

tick {
  vel = vel * drag + steer.dir * accel
  pos = clamp(pos + vel, (-1, -1), (1, 1))
}

pass draw: graphics(screen, clear = (0.05, 0.05, 0.08, 1)) {
  push { at: f32x2 = shown(pos), size: f32 = 0.1, color: f32x4 = (1, 0.6, 0.1, 1) }
  vertex(i: vertex_index) -> position {
    let corner = (f32(i - 1) * 0.5, if i == 0 then -0.5 else 0.5)
    (corner * size + at, 0, 1)
  }
  fragment -> color0 { color }
  draw 3
}

-- slice.pk
world slice {
  rate 60
  seat pad: Stick
  shape(steer = pad)
  budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
}
```

**The edits.**

| Edit | Source | Result |
|---|---|---|
| Constant | `const accel: fixed = 0.006` | A new `shape` image. Interface and layout are unchanged, so plan B differs in one hash, and the migration is the identity copy |
| Layout, carried | Add `spin: fixed = 0` to `state` and `spin = spin + steer.x * 0.01` to `tick` | The block grows from 32 to 40 bytes; `spin` starts at its default. Derived |
| Layout, refused | `pos: vec2<i32> = (0, 0)` | Refused with §7's wording until `migrate { pos = round(old.pos) }` is added |

**Choices that matter** (the syntax test should vary them):

1. Blocks carry the effect, so authors never write one.
2. Every state field has a default, which is what makes migrations derivable.
3. `shown(x)` is the only crossing from `sim` to `present`, which defines interpolation and the present block.
4. Literals are typed by context, with no suffixes.
5. Fields and inputs are in scope by bare name, rather than through `self.`.

Choices that do not matter: braces against indentation, the comment marker, keyword spellings.

## 10. The bootstrap compiler in C#

**Stages and forms.**

| Stage | Form produced |
|---|---|
| Parse (hand-written, error-recovering) | **CST**, lossless with trivia, for the formatter and LSP |
| Lower | **AST** |
| Resolve | Interfaces loaded by hash from `module.lock` |
| Check: types, effects, ranges, definite assignment | **Typed AST** |
| Lower | **PIR**: SSA with *structured* control flow (if and loop with merge points and static loop bounds), values typed with layouts, operations and stack annotated |
| Analyse PIR | Costs, GPU races, layout descriptors, migration diffs |
| x86-64 back end | Instruction selection, **MIR** with virtual registers, linear-scan allocation, a typed encoder with branch relaxation, then PKM |
| SPIR-V back end | Inline everything, emit words, store the blobs in the image's meta |
| `compose` | The plan |
| `publish` | Hash, sign, push |

**How the back ends share.** Both start from PIR. Structured control flow is what SPIR-V demands (`OpSelectionMerge`,
`OpLoopMerge`; SPIR-V specification §2.11), and it costs x86 nothing. Layouts are decided once, so a push block's CPU
struct and its SPIR-V `Offset`s come from one descriptor.

**Under 100 ms.**

- **Resident.** The compiler runs as `puckc serve`, one warm process per editing machine. The node `spawn`s it as a
  worker process, and it exits with the node: it is a tool, not a service (driver 6). **Measured:** a .NET start
  takes 52 ms median (p90 123), and each stage's first use pays 5 to 7 ms of JIT against 20 to 30 µs warm (`startup`,
  `spirv-emit`).
- **Incremental by module.** A `build_key` hit returns at once. A miss rebuilds one module, and rebuilding stops where
  the interface hash is unchanged. Function-level caching comes later.
- **Expected:** single-digit milliseconds for the slice's ~60 lines. This is not yet measured; P1's test measures it.
- **Timings logged.** The old front end recorded none (read, inventory), so `puckc` logs its own.

**What it learns.**

| From | Taken | Avoided |
|---|---|---|
| Old front end | <ul><li>Coded diagnostics with problem, fix and example</li><li>"Did you mean" by edit distance (`DocumentNearestNames.cs:37-50`)</li><li>One compile session for the CLI, the LSP and worlds</li><li>Every input's digest recorded for cache validity</li><li>Limits on compile-time evaluation</li><li>Q48.16 with ties-to-even</li><li>Bounded pools</li></ul> | <ul><li>The central JSON stage (`WorldDocumentEmitter.cs:77-88` lowers to `JsonObject`), and what it forced: source maps, a 5.6K-line decompiler, fixes scraped from strings</li><li>Modules spliced into the AST with interpolated names</li><li>Composition at both compile and load time</li><li>Untyped module parameters that always pass (`DocumentLowering.cs:2903-2906`)</li><li>30 `[ThreadStatic]` fields</li><li>Rules compiled twice</li><li>A double evaluator beside the fixed one</li><li>Order by document and import tier</li></ul> |
| Forge emitters | <ul><li>Typed operands that make invalid encodings unrepresentable</li><li>Fixups resolved in one final pass</li><li>Byte-exact deterministic output</li><li>An oracle that checks encodings (`ThumbEmitter.cs:58-66`): the emulator then; execution and `spirv-val` for us, which caught the probe's operand-order bug</li></ul> | <ul><li>Lowering the document straight to machine code with no IR (`AgbCartridgeCompiler.Compile`, one 1,100-line method)</li><li>A memory map placed by hand in constants and a comment (`AgbCartridgeCompiler.cs:9-17`)</li><li>Branch reach thrown as an error at emit time instead of relaxed</li></ul> |

**Moving into the language.** Once the slice holds:

1. Write the compiler in the language, as a tool with a declared budget (sources up to 1 MiB, up to 1M nodes).
2. C# builds it, giving image₁. image₁ builds image₂, and image₂ builds image₃.
3. **image₂ must equal image₃ byte for byte.**
4. The node then `spawn`s the compiler as a worker process like any product, and C# is retired.

## 11. The release and update model's interface to the core

**A release is a signed manifest**, in canonical text (LF, ASCII, sorted within sections), so the stub needs no JSON:

```
puck-release 1
channel test
sequence 42
parent 9c1e…                    SHA-256 of release 41's manifest
stub.win 3a77… 8704             hash and size
stub.linux 51d0… 16384
node 77ab… 2210                 the node plan
world slice e019… 1204
object 0b44… 908                the closure: every product a plan names, sorted
signer 5f2c…                    hash of the signer certificate (root → signer, channels, not_after)
signature 8d1a…                 Ed25519 (RFC 8032) over every byte above this line
```

**Trust.**

- The root public key is compiled into the stub.
- The owner signs one certificate per publishing machine, so each signs with its own key and no secret is shared.
- A node accepts a head only if:
  - the chain verifies;
  - `sequence` exceeds the last one it saw;
  - `parent` reaches the last head it saw.
- The old model chained root, issuing and application keys on ECDSA P-256 (read:
  `src/Puck.Launcher/Release/ReleaseSigner.cs:22`).

**From an edit to a release.**

1. The developer saves.
2. `puckc serve` compiles the changed modules.
3. `compose` builds the plan.
4. `publish` writes `sequence n+1` with `parent` set to the head, signs it, pushes the missing objects, then posts the
   head with compare-and-swap on `parent`.
5. If another machine published first, `publish` recomposes on the new head and retries.

The editing machine's own node takes the update from the channel like every other node. There is no second path.

**The channel's interface** (the server itself is out of scope):

```
GET  /c/<ch>/head[?after=<seq>]   signed manifest; 'after' long-polls (204 after 25 s)
GET|HEAD|PUT /o/<sha256>          immutable objects, Range allowed; PUT is re-hashed by the server
POST /c/<ch>/head                 409 unless sequence = head+1 and parent = head
GET  /d/<build_key>               "image <hash> interface <hash>": skip compiling
GET|POST /r/<ch>/report[?after=<n>]  nodes post, anyone reads: per node and world, the switch tick or a refusal's text
```

**Fetch and verify by hash.** The stub, and the node through `host.fetch`, stream each object into `cas/tmp` while
hashing it. If the hash equals the name, they fsync and rename the file to `cas/ab/<hash>`; only then is it mapped.

M1's path:

1. save;
2. compile (under 100 ms);
3. publish (kilobytes);
4. the long-poll wakes each node, which fetches kilobytes;
5. a worker creates pipelines;
6. the switch at the next tick.

Expected well under 2 s on the LAN; still to measure.

**Joining and catching up.**

1. A new machine gets the stub once: the channel page shows its hash, and `sha256sum` checks it.
2. The stub verifies the head, fetches the closure, maps the node plan and starts.
3. A world the machine owns starts from genesis or from a snapshot product.
4. A replica fetches the authority's latest **snapshot** (`layout_hash, tick, arena bytes`) and the `TickInput`s since
   then. It replays to the live tick, checking each tick's hash against the authority's.

## (a) Decisions

| Choice | Rejected | Why |
|---|---|---|
| Every running thing is a world, with a role per node | A world per process; a player as a document that travels as a projection (the old model, read: `src/Puck.World.Server/README.md:2319-2342`) | Driver 1; one mechanism for authority, replay and transfer |
| Cross-world data is a recorded delivery, at least one tick late | Live reads; floats converted on arrival | Deterministic regardless of schedule |
| One ABI and one image for Windows and Linux | An ABI and an image per OS | Half the products; identical simulation bytes |
| Our own container; PE/ELF for the stub only | Modules through the OS loader | The hash covers what is mapped; imports by interface; no loader policy |
| The stub is the only door to executable memory | The node maps its own code | M5 by structure; W^X in one place |
| The stub is written in the language and emitted by `puckc` | NativeAOT (needs a C linker); C | No outside toolchain; the 2060 can build it |
| SHA-256 names; Ed25519 signs | BLAKE3; SHA-512/256; ECDSA P-256 | 2.2 GB/s measured with SHA extensions (3 of 4 machines); `sha256sum` is everywhere; Ed25519 verification is simple |
| Plain HTTP; integrity from hash and signature | TLS | Linux has no TLS in the OS; release confidentiality is not needed on the LAN |
| Plans composed once, by the compiler | Composition at load | Nodes only map; proofs live in one place |
| Simulation on the CPU; presentation on the GPU | Deterministic GPU simulation now | Bit identity across vendors is unproven |
| No heap; static capacities | Runtime growth with admission (the old arena doubled rows, read: `docs/reference/state/arena.md:86-90`) | Driver 9 by construction |
| Effects inferred from blocks | Annotations; a separate shader language | Small for artists; one language |
| Order derived from reads; cycles refused | Document order | Mixing modules must not depend on import order |
| Migrations derived from layout diffs | Hand-numbered versions; re-seeding changed rows (the old reload) | Driver 3 |
| A resident C# compiler | A process per edit; a NativeAOT compiler | 52 ms start measured; AOT needs a linker |
| xcb on Linux for the slice | Wayland first | One path covers gamescope, XWayland and X11; Wayland later behind `os` |

## (b) The slice's pieces and interfaces (question 12)

**Frozen before parallel work starts.** Each is specified above; the lead writes them to `experimental/vNext/spec/`
when it chooses:

- `lang.md`: one page, from §9;
- `pir.md`: C# records;
- PKM (§8);
- Plan (§2);
- HostTable and the ABI (§8);
- `TickInput` (§1);
- layout and hash (§3);
- the manifest and the channel (§11).

| Piece | Machine | Builds | Consumes / provides | Test (written first, seen failing) |
|---|---|---|---|---|
| **P1 compiler** | 4070, Windows | <ul><li>`puckc`: parse, check, PIR</li><li>The x86-64 back end</li><li>The PKM, PE and ELF writers</li><li>`compose` with derived migrations</li><li>`serve` and the `publish` client</li></ul> | Provides lang, PIR, PKM, Plan and the ABI | <ul><li>Encodings checked by execution</li><li>`puckc build slice` gives equal bytes on Windows and WSL</li><li>A warm compile of the slice is logged under 100 ms</li><li>Step 6 is derived, or refused with §7's wording</li></ul> |
| **P2 GPU and Linux** | Steam Machine, RADV | <ul><li>The PIR → SPIR-V back end</li><li>The `gpu` module: device, swapchain, frame program, timeline polling</li><li>`os.linux`: an xcb window, `VK_KHR_xcb_surface`, the evdev stick</li></ul> | Consumes PIR and the HostTable; provides `gpu` and `os` | <ul><li>`spirv-val` on every blob</li><li>Pipelines created on RADV</li><li>Readback of the clear colour and of the shape's colour at its centre</li><li>No waits in the frame-thread log</li></ul> |
| **P3 stub and channel** | 2060, Windows; C# and the language only, no C++ | <ul><li>Stub modules: SHA-256, SHA-512, Ed25519 verify, HTTP GET, CAS, map, the HostTable</li><li>The C# signer for `publish`</li><li>A channel server tool</li><li>`os.win`: a Win32 window, `VK_KHR_win32_surface`, XInput</li></ul> | Consumes PKM and the HostTable; provides the manifest, the channel and `os.win` | <ul><li>RFC 8032 vectors in C# and in the language</li><li>A flipped byte is refused and never mapped</li><li>Step 1 on Windows and on Linux</li><li>Fetch by hash over the LAN</li><li>Low-end timings</li></ul> |
| **P4 player and measures** | Deck, test channel only; its source goes through git, and the 4070 publishes it | <ul><li>`std.measure`: a frame-time ring, a per-tick hash log, the memory peak from `/proc/self/status`</li><li>A stick-trace recorder and replayer</li><li>The M1 to M8 procedure</li><li>The Steam Input stick on evdev</li></ul> | Consumes `TickInput` and the report stream | A 10,000-tick trace recorded on the 4070 replays on the Deck with an empty hash diff, across a mid-run update |

**Slice steps by piece.**

| Step | Pieces |
|---|---|
| 1 | P1 (a subset) and P3's map |
| 2 | P2 and P3's `os` |
| 3 | P2 |
| 4 | P1 |
| 5 | P3 |
| 6 | P1 and P2 |
| 7 | P2 and P3, then P4 measures all |

## (c) Experiments run

| Probe | Question | Result |
|---|---|---|
| `native-image` | Can our emitter make a PE and an ELF that run with no linker and reach the OS and the Vulkan loader? | Yes. A 1,536-byte PE (kernel32 only, ASLR, NX) prints and reads Vulkan 1.4.363. An 8,689-byte PIE ELF (`libc.so.6`, 4 `GLOB_DAT` relocations) reads 1.3.275 in WSL. The PE starts in 19.7 ms median |
| `map-call` | What do mapping and calling across modules cost? | 64 KiB: 17 + 2.4 µs on Windows, 31 + 3.2 µs in WSL. A slot call takes 1.25 against 1.08 ns direct on Windows, 1.12 against 1.11 ns in WSL |
| `spirv-emit` | Can our emitter make valid Vulkan SPIR-V? | Yes, after `spirv-val` caught one operand-order bug: 908 + 464 bytes in 30 µs warm |
| `startup` | Can the compiler start per edit? | No: .NET starts in 52 ms median (p90 123). The compiler is resident |
| `hash-choice` | Does .NET have Ed25519? How fast are SHA-256 and SHA-512? | .NET 11 has no Ed25519 or SHA-512/256. SHA-256 runs at 2,234 MB/s against 677 for SHA-512 (Zen 4, SHA extensions) |

**Still needing the other machines:**

- `hello.elf` on SteamOS (the Steam Machine and the Deck);
- `map-call` on real Linux kernels;
- software SHA-256 on the 2060's i5-8400;
- pipelines from `spirv-emit`'s blobs on RADV.

## (d) Risks and open questions, each with the cheapest test that settles it

1. **The Deck's stick in Desktop Mode:** an evdev gamepad through Steam Input, or lizard mode? Test: `evtest` while a
   Steam shortcut runs.
2. **Calling libc from the ELF entry point on SteamOS.** Test: `./hello.elf` on the Deck and the Steam Machine. On glibc
   older than 2.34, add `DT_NEEDED libdl.so.2`.
3. **xcb under Deck Desktop Mode and gamescope.** Test: `echo $XDG_SESSION_TYPE $DISPLAY` there, then P2's window.
4. **Defender or SmartScreen on a `.exe` the stub writes.** Test: the stub on the 2060 fetches `hello.exe` over the LAN
   and runs it.
5. **Windows stack walks through our frames.** Frame pointers serve `perf`; ETW and crash dumps need
   `RtlAddFunctionTable`. Test: register one function, then walk it in WPA.
6. **A warm C# compile under 100 ms.** Test: P1's log of ten edits to the slice.
7. **ns/op drift on the Deck,** whose CPU and GPU share a power budget (read: lead's `assumptions.md`). Test: an hour of
   tick times against the calibrated bound, under GPU load.
8. **A stalled replica at a switch.** Test: delay one replica's pipelines by 2 s, then check that it stalls, catches up,
   and ends with equal hashes.
9. **Deterministic GPU simulation (open).** Test: an integer-only compute kernel hashed on NVIDIA and RADV over 10,000
   steps.
10. **Per-block hashing in big worlds.** Test: a 64 MiB arena that writes 1% per tick, timed on the 2060.
11. **TLS beyond the LAN (open).** Decide before any internet channel exists.
12. **RADV ACO register spills,** an old miscompile (read: `docs/upstream/mesa-aco-gradient-spill.md`). Test: P2 reads
    each pipeline's register counts through `VK_KHR_pipeline_executable_properties`.

**Brief claims checked.**

- "dxc cost 410 s and 3 to 6 fps": holds. It was 410 s, and 38.2/41.0/44.8 fps against 33.8/35.3/41.6, a difference of
  3.2 to 5.7 (read: lead's `history.md:491`).
- "22.9 GB against 8.6 GB": holds (lead's `assumptions.md`).
- "A JSON stage": holds (`WorldDocumentEmitter.cs:77-88`).
- The old stub, listed among the release model's ideas: it only selected and started a version. Fetching and verifying
  ran in the game and in setup (read: `src/Puck.Launcher.Stub/Program.cs:5-7`), so a stub that fetches and verifies is
  new here.
- `docs/reference/recording.md`: it covers video capture, not replay. Replay is documented in
  `src/Puck.World.Server/README.md:2957-3227`.
- "The 2060 has no C++ build tools": not checked from here.
