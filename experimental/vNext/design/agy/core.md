# Puck vNext Core Architecture

Core design for Puck vNext: the eight foundational constructs (**world**, **module**, **state**, **tick rule**, **pass**, **budget**, **hot-update contract**, **code loader**), semantic core, C# bootstrap compiler, release-channel interface, four-machine slice plan, probe measurements, and open risks. Everything compiles from one language into content-addressed `x86-64` (`PuckCall`) and `SPIR-V 1.6` binaries executed inside a GC-free native node under static budgets.

### Charter Alignment
- **D1 Peer worlds (M2):** `WorldHeader` (256 B), `50,400 Hz` grid, `< M` snapshot reads, 3-phase escrow (§1).
- **D2 Modules composed once:** Typed `.pmx` + `.plk` world graph, `interface_hash` pinning (§2).
- **D3/D4 Hot update & release (M4, M5):** Same-tick `SwapSchedule`, auto/checked `migrate`, `PRL1` signed manifest, `release-policy.bin` (§7, §11).
- **D5 Content-addressed:** SHA-256 (`interface_hash`, `artifact_hash`, `PayloadPin`) shared cross-OS (§2, §8, §11).
- **D6/D11/M7 Node-per-machine, Deck bar:** Off-frame worker pool, `@place(auto)` crossover, zero frame-thread allocs (§5, §6).
- **D7/M8 Language is the engine:** Staged effects/ownership/budgets/uniformity, errors with `fix:` (§9, §10).
- **D8/M6 Native, minimal deps:** `.pmx` W^X, `PuckCall`, direct PE32+/ELF64 stubs, Vulkan 1.3 + SPIR-V 1.6 (§8, §10, §c).
- **D9/D10/M2/M3 Bounded & deterministic:** `SimArena`/`SimScratch`/`PresArena`, `TilePool`, Q48.16 saturating ties-to-even, `PCG32-XSH-RR` (§3, §4, §6).

---

## 1. World — Players Are Worlds

### What It Is
A **world** is the atomic unit of authoritative simulation, ownership, and isolation. Zones, tables, consoles, servers, and **players** are identical `WorldSlot` objects owning private arenas, RNG, tick rate, authority key, and bounded message ports. A single node process runs up to `MAX_WORLDS` (64) worlds interleaved deterministically on one master clock.

### Concrete Interface
- **Identity & Clock:** `WorldId = sha256(creator_ed25519_pk || le64(nonce))` (32 B). `AuthorityId = { ed25519_pk: [u8; 32], epoch: u64 }`. Master clock `50_400 Hz` (`docs/reference/hosting.md:195-198`); `step_width = 50_400 / rate_hz` (`840` at 60 Hz).
- **C ABI Layout (`WorldHeader`, 256 B, 64 B-aligned):**
  ```c
  struct WorldHeader { // 256 B
    u8  world_id[32];        // 0x00 immutable
    u8  auth_pk[32];         // 0x20 current authority
    u64 auth_epoch;          // 0x40 monotonic per transfer
    u8  graph_hash[32];      // 0x48 active .plk SHA-256
    u8  state_hash[32];      // 0x68 latest committed sim SHA-256
    u64 master_tick;         // 0x88 last completed master tick
    u64 local_tick;          // 0x90 monotonic world tick
    u32 step_width;          // 0x98 master ticks per step
    u32 flags;               // 0x9C AUTH=1, PAUSED=2, ESCROW=4, PROXY=8
    u64 sim_arena_ptr;       // 0xA0 SimArena base
    u64 sim_scratch_ptr;     // 0xA8 SimScratch base
    u64 pres_arena_ptr;      // 0xB0 PresArena base
    u64 view_ring_ptr;       // 0xB8 ViewRing[3]
    u64 inbox_ptr;           // 0xC0 bounded PortMsg ring
    u64 outbox_ptr;          // 0xC8 bounded PortMsg ring
    u8  stats[48];           // 0xD0 ops, active slots, escrow watermark
  };
  ```
- **Cross-World Visibility & Crossing:** Worlds share zero mutable pointers. World `W_a` reads `W_b`'s `pub view` snapshot at `W_b.master_tick <= M` (`< M` for same-tick peers, eliminating order dependence) and sends fixed `PortMsg` records via `outbox -> inbox`. A player world `W_player` projects a linked portal row (`WorldId`) inside `W_zone`. Zone transfers (`W_zoneA -> W_zoneB`) run a 3-phase escrow (`WorldTransferEscrow.cs:95-353`): **Reserve** (freeze cohort `ESCROW=4`, reserve arrival slot with deadline + nonce) -> **Detach/Commit** (ship `WorldMobilityIdentity{world_id, epoch+1}`, state, `unconsumed_dt`; destination sweeps only `unconsumed_dt`) -> **Abort** on deadline expiry. Whole-world authority transfer freezes `W` at tick `T`, ships `(WorldHeader, SimArena, CommandLog_tail)`, verifies `state_hash`, increments `auth_epoch`, and flips `AUTH`.
- **Multi-World Wave Interleaving:** Active worlds step in deterministic `(next_master_tick, lex(world_id))` order (`WorldInstanceHost.Waves.cs:15-116` upgraded from name-order to `WorldId`). Peers sharing `next_master_tick == M` form a **wave** running parallel `tick`s over frozen `< M` snapshots; `outbox -> inbox` deliveries settle in `WorldId` order before `M + 1`.
- **Syntax:** `world <name>(rate: <hz>Hz) { use ...; connect ... }`

### Compiler Proofs & Rejection
- **Proved:** Only `in view` reads and `SimSafe` `PortMsg` writes cross world boundaries; `Handle<T>` is stamped by owning world so cross-world indexing fails type-checking.
- **Error (`E101`):**
  `E101: cannot mutably borrow zone.entities across world boundary (player.puck:18:9)`
  `fix: send typed port message emit zone.damage_port(DamageReq{...}) and handle in zone.tick.`

### Drivers & Cost
- Serves D1, D9 (`MAX_WORLDS` fixed), D10 (wave barrier). Cost: 1-tick snapshot lag between same-tick peers and fixed per-world `ViewRing`/`PortMsg` memory.

### Slice Usage
`slice_zone` occupies `WorldTable[0]` (`60 Hz`, `step_width=840`). Adding `player_world` places it in `WorldTable[1]` linked via `port` + `view` with zero structural changes.

---

## 2. Module — Composition, Compilation, Publication & Hot Update

### What It Is
A **module** (`.pmx`) is the single unit of compilation, content addressing, publication, and hot update. Composition is separate and runs once per version into a **composed world graph** (`.plk`), replacing old Puck's split library/document imports, untyped templates, and JSON namespace rewriting (`ModuleResolver.cs:16`, `WorldDocumentEmitter.cs:1245-1450`).

### Concrete Interface
- **Hashes:**
  - `interface_hash = sha256(canonical_public_sigs || dep_interface_hashes || compiler_abi_ver)`.
  - `artifact_hash = sha256(pmx_bytes_with_hash_zeroed)` covering `source_tree_hash`, `compiler_id_hash`, `interface_hash`, `dep_interface_hashes`, `.text`, `.spv`, `.rodata`, `.meta`, `.iat`.
- **Naming:** Aliases bind to pinned `interface_hash`es (`import math = "std/fixed" @ sha256:9f3a...`) and type-check against the interface alone—never speculative expansion (`WorldDocumentEmitter.cs:1232-1243`).
- **Composed Once (`.plk`):** Build/publish produces `world_graph_hash = sha256(.plk)` containing: topologically sorted module slots (`0..M-1`, `artifact_hash`, `interface_hash`), static `SimArena` offsets, pre-sorted rule schedule batches, pre-solved Vulkan `VkMemoryBarrier2` pass DAG, and composed budget proof.
- **Cost Composition:** Persistent CPU/GPU = `sum(modules)`; scratch/transient GPU = `max(parallel_batch_sum)` via DAG interval coloring; ops = `critical_path_sum(dag)`.
- **Syntax:** `module <name> { ... }` and `use <alias> = <mod>(...)`.

### Compiler Proofs & Rejection
- **Proved:** Acyclic module graph, `interface_hash` equality, unique hygienic symbol IDs (no string-prefix hacks), composed budget `<= profile_ceiling`.
- **Error (`E150`):**
  `E150: module interface mismatch for physics (slice.puck:3:1): expects sha256:4b12 (speed: q48<m/s>), got sha256:77aa (speed: q48)`
  `fix: update world.lock pin to sha256:77aa or restore unit m/s on MoveConfig.speed.`

### Drivers & Cost
- Serves D2 (zero runtime glue), D5 (content-addressed reuse), D3 (unchanged `interface_hash` avoids recompiling dependents). Cost: 1 indirect slot load on cross-module calls (~1–2 cycles).

### Slice Usage
`slice.pmx` (module code + SPIR-V + layout) composes into `slice.plk` (1 slot, 1 `tick`, 1 `render_pass`).

---

## 3. State — Bounded Flat Arenas & Deterministic Hashing

### What It Is
**State** is all persistent and transient world data, stored in three pre-allocated flat native byte arenas with zero pointers and zero GC. Authoritative `SimArena` is strictly isolated from `PresArena`/GPU memory so simulation hashes stay bit-identical across Windows and Linux.

### Concrete Interface
- **Three Arenas:** `SimArena` (persistent sim, hashed every tick), `SimScratch` (reset to 0 post-tick, unhashed), `PresArena` (`ViewRing[3]` + GPU `DeviceMemory`, unhashed).
- **Layout:** Canonical `#[repr(C, little)]`, alignment `min(8, sizeof)`, compiler-inserted zeroed padding `_padN`. Dynamic containers are forbidden; fixed storage uses `Pool<T, N> { count: u32, free_head: u32, gens: [u32; N], alive: [u64; ceil(N/64)], items: [T; N] }` and `Handle<T> { index: u32, gen: u32 }`.
- **Versioning:** `.pmx` embeds `LayoutDesc` entries `(id: u32, name_hash: u64, type_tag: u16, offset: u32, size: u32, default_off: u32)` and `layout_hash = sha256(LayoutDesc)`. Stable `@id(n)` tags track fields across edits.
- **Determinism Hash (`state_hash`):** Computed over `SimArena` + active `outbox` only. Using `ArenaHash.cs:136-192` dirty-block caching over 4 KiB blocks: only `mut`-accessed blocks recompute `block_hash[b] = sha256(block_bytes)` at tick end; `state_hash = sha256("puck.state.v1\0" || le64(local_tick) || block_hash[0..B-1] || active_outbox)`. Every tick, clean block `local_tick % B` is re-hashed and verified to catch stray writes.
- **GPU State:** Vertex/uniform/bake buffers live in GPU VRAM (`PresArena`), derived one-way from `ViewRing[3]` (`q48 -> f32`). Excluded from `state_hash` because GPU FMA contraction, transcendentals, and rasterization vary between NVIDIA and RADV.
- **Syntax:** `state <Name> { @id(1) field: Type = default }` and `view <Name> { ... }`.

### Compiler Proofs & Rejection
- **Proved:** Every `state` field is `SimSafe` (`q48`, `q32`, integers, `bool` `0`/`1`, `Handle<T>`, `RngStream`, `[T; N]`, `Pool<T, N>`). No `f32`/`f64`, pointers, or unbounded containers; all padding bytes zero-initialized.
- **Error (`E205`):**
  `E205: type f32 is forbidden inside simulation state (slice.puck:9:5)`
  `fix: use q48<m/s> for deterministic simulation or move velocity_x to view.`

### Drivers & Cost
- Serves D10/M2 (zero-serialization cross-OS hash), D9/M3 (static bounds, no GC), D3/M4 (`LayoutDesc` migrations). Cost: explicit zero-padding stores and upfront `Pool<T, N>` sizing.

### Slice Usage
`ShapeState { @id(1) pos_x: q48<m>, @id(2) pos_y: q48<m>, @id(3) rng: RngStream }` (32 B in `SimArena`), hashed in 1 block every tick.

---

## 4. Tick Rule — Fixed-Point Transitions, Ordering & Tear-Free Reads

### What It Is
A **tick rule** is a bounded, deterministic `Sim` state transition reading quantized `CommandFrame` inputs, `const`s, and `< M` peer `view`s, mutating only its declared `SimArena` slice, and publishing a tear-free `view`.

### Concrete Interface
- **Signature & ABI:**
  `tick step_shape(mut s: ShapeState, in cmd: StickInput, out v: ShapeView) @phase(integrate) @budget(ops: 256)`
  `PuckCall` ABI: `u32 tick_fn(SimCtx* ctx, void* state_mut, const void* inputs_ro, void* view_out)` (`0` = ok, non-zero = trap; `SimCtx` exposes `local_tick`, `SimScratch`, `outbox`—zero allocators or clocks).
- **Fixed-Point & Seeded RNG:**
  - `q48` (Q48.16, `i64`), `q32` (Q32.32), dimensional units (`q48<m>`, `q48<s>`, `q48<m/s>` from `dsl.md:1289-1325`).
  - **Saturating ties-to-even:** Derived from `SignedFixedPointArithmetic.cs:20-63,202-242` (128-bit `imul` + `shrd`, branchless clamp `[i64::MIN+1, i64::MAX]`); division requires `NonZero<q48>` or `div_or(a, b, fb)`. Pure-integer Q60/Q61 `sin`/`cos`/`atan2`/`sqrt` (`FixedQ4816.Trigonometry.cs:53-290`).
  - **`RngStream`:** `PCG32-XSH-RR` seeded from `sha256(world_id || slot || rule_id)`, stored in `SimArena` and passed exclusively as `mut RngStream` (non-copyable, fixing `Pcg32XshRr.cs` / `FixedRateAccumulator.cs:25-32` struct-copy bugs).
- **Ordering:** `.plk` builds a DAG over `@phase(input|integrate|resolve|emit)` and `in`/`mut` sets. Disjoint `mut` rules run in parallel; conflicting `mut` rules without `@before`/`@after` fail compile.
- **Commands (`StickInput`):** Off-tick input quantizes into `StickInput { x: i16 /* Q0.15 */, y: i16, buttons: u32 }` stamped `(world_id, local_tick)` into `CommandLog`.
- **Tear-Free Reads (`ViewRing[3]`):** Triple-buffered `ViewSlot[3]` with `atomic<u64> published_seq = (slot_idx, ver)`. Tick writes the unpinned free slot (`q48 -> f32` one-way) with release store; frame thread acquire-loads and pins `slot_idx` with zero locks or tearing across 60 Hz sim vs 90/144 Hz display.

### Compiler Proofs & Rejection
- **Proved:** `Sim` effect (no floats, clocks, I/O, GPU calls, `mut` aliasing, or unbounded loops); denominators non-zero.
- **Error (`E201`):**
  `E201: float f32 forbidden in tick rule step_shape (slice.puck:22:14)`
  `fix: compute in q48::from_q15(cmd.x) * MOVE_SPEED * DT and cast to f32 only when writing ShapeView.`

### Drivers & Cost
- Serves D10/M2, D11/M7 (lock-free `ViewRing[3]`), D7 (static conflict DAG). Cost: 3× `view` bytes and ~3–4 extra cycles per saturating 128-bit `q48` mul.

### Slice Usage
`step_shape` integrates `StickInput` at `4.0m/s` (`DT=1/60s`), clamps `pos_x, pos_y` to `[-0.85m, 0.85m]`, and writes `ShapeView { cx: f32, cy: f32 }`.

---

## 5. Pass — Unified CPU/GPU Frame Graph & Compiler Safety Proofs

### What It Is
A **pass** is a `Pres` or `Gpu` unit in a world's frame graph reading `ViewRing[3]` and `PresArena` to produce swapchain output without allocating or stalling the frame thread.

### Concrete Interface
- **Frame Thread Structure:** (1) Pin `ViewRing[3]`; (2) `vkAcquireNextImageKHR` (on `SuboptimalKhr`, finish present before recreating swapchain per `VulkanFramePresenter.cs:14-16`); (3) run `cpu_pass` into pre-mapped `FrameRing[2].staging_bar`; (4) submit pre-recorded/validated command buffer with static `VkMemoryBarrier2` transitions from `.plk`, signaling timeline `frame_seq`; (5) `vkQueuePresentKHR` + `VK_KHR_present_wait` / `VK_GOOGLE_display_timing` (`docs/reference/hosting.md:292-308`).
- **One Language CPU+GPU & Placement:** The `Gpu` subset drops recursion, function pointers, strings, and pointers; it allows `f32`/`f16`/`i32`/`u32`, vectors, `mat4`, bounded `for 0..K`, subgroup ops, and `StorageBuffer`/`Image` handles. `@place(auto)` chooses GPU iff `work_items >= 4,096`, `vgprs <= 128`, and consumer is GPU (avoiding PCIe readback); else lowers to x86-64 `cpu_pass`.
- **Resource Declarations:** Pass parameters (`in`, `out`, `push`) synthesize Vulkan `DescriptorSetLayout`s (`Set 0` frame, `Set 1` pass, `push_constant <= 128 B`) directly into `.pmx`.
- **GPU Safety & Driver-Bug Proofs (Direct SPIR-V Lowering):**
  1. Bounds proofs or clamped guards on buffer indexing; `StorageBuffer < 2 GiB` (`2^31 - 1`) avoiding NVIDIA `OpArrayLength` zero-return (`VulkanLogicalDevice.cs:139-146`).
  2. Static `.plk` `VkMemoryBarrier2` + `ImageLayout` validation.
  3. Divergent `barrier()` rejection (`E310`), plus enforced `docs/upstream/` mitigations: force-inline GPU helpers (no `[noinline]` -> NVIDIA `DEVICE_LOST`), unsigned-offset mod (no negative `OpSRem`), unroll small local tables, bitwise `&`/`|` before barriers (Turing `2060` short-circuit bug), `groupshared < 16 KiB`, and `VGPR <= 224` (preventing Mesa RADV/ACO >256 spill miscompile).
- **Frame Thread Prohibitions:** No file/net I/O, `vkAllocateMemory`, `vkCreate*Pipelines`, `vkDeviceWaitIdle`, tile bakes, or compiler runs.
- **Syntax:** `render_pass <name>(...) { vertex { ... } fragment { ... } }` / `compute_pass <name>(...)`.

### Compiler Proofs & Rejection
- **Proved:** Uniform barriers, bounded indices, valid barrier DAG, `groupshared <= 16 KiB`, `VGPR <= 224`, zero `SimArena` writes.
- **Error (`E310`):**
  `E310: workgroup_barrier() inside divergent branch (if local_id.x < count) (pass.puck:14:9)`
  `fix: hoist workgroup_barrier() outside the local_id-dependent branch so all threads execute it.`

### Drivers & Cost
- Serves D7/D8 (direct SPIR-V 1.6, zero `dxc`), D11/M7, D9. Cost: no unbounded GPU recursion/dynamic local arrays; strict VGPR cap favors multi-pass tiling over uber-shaders.

### Slice Usage
`draw_shape` takes `ShapeView` (16 B push constant) and draws an SDF circle over clear background via 1 fullscreen triangle (`vertex_id` only, 0 vertex buffers).

---

## 6. Budget — Static Bounds & Zero Post-Boot Allocation

### What It Is
A **budget** is a compile-time contract on modules and worlds bounding `cpu_state`, `cpu_scratch`, `gpu_persistent`, `gpu_transient`, `gpu_bake`, `tick_ops`, and `pass_ops`. It guarantees **no allocation path past the budget** after boot.

### Concrete Interface
- **Syntax & `deck` Profile Ceilings:**
  ```puck
  budget slice_budget {
      cpu_state: 64 B, cpu_scratch: 256 B, gpu_persistent: 0 B,
      gpu_transient: 1 MiB, gpu_bake: 0 B, tick_ops: 256, pass_ops: 512,
  }
  ```
  Default `deck` profile caps: `cpu_state <= 64 MiB`, `cpu_scratch <= 16 MiB`, total GPU (`persistent+transient+bake`) `<= 4 GiB` (preventing old Puck's 22.9 GB spike on 8.6 GB Deck), `tick_ops <= 2_000_000`.
- **Compiler Proof:** Arena/pool sizes are constant; `SimScratch`/`gpu_transient` peaks are solved by DAG liveness interval coloring; bakes require bounded `TilePool<TileDesc, MAX_TILES>` (LRU frustum-driven); `tick_ops`/`pass_ops` sum weighted `PuckIR` basic blocks over constant-bound `for 0..K` loops (recursion/unbounded `while` forbidden).
- **Runtime Enforcement:** Boot performs **one** `VirtualAlloc`/`mmap` for CPU arenas and **one** Vulkan `DeviceMemory` pool allocation (`64 MiB` static / `4 MiB` sparse pages per `VulkanMemoryArena.cs:24-33`). `HostVTable` passed to `.pmx` contains **zero** heap/VRAM allocator pointers. `SimScratch` and `FrameRing[slot]` reset offsets to `0` per tick/frame.

### Compiler Proofs & Rejection
- **Proved:** Summed/colored bounds `<= declared <= profile`; WCET ops `<= budget`; zero allocator imports in `.pmx`.
- **Error (`E350`):**
  `E350: slice_zone gpu_bake (10.0 GiB) exceeds deck ceiling (2.0 GiB): sdf_tiles 9.5 GiB + shadows 0.5 GiB (slice.puck:5:5)`
  `fix: reduce TilePool<SdfBrick, N> capacity N from 65536 to <= 12288 tiles (<= 1.8 GiB).`

### Drivers & Cost
- Serves D9/M3 (zero post-boot allocs/OOM), D11/M7. Cost: explicit `Pool<T, N>` capacities and static loop bounds.

### Slice Usage
`slice.puck` reserves `64 B` state, `256 B` scratch, `1 MiB` GPU transient; 1-hour run allocates `0 B` post-boot (`M3`).

---

## 7. Hot Update — Same-Tick Swap, Migrations, GPU Drain & Self-Updating Core

### What It Is
The **hot-update contract** governs live replacement of constants, CPU `.text`, `.spv` shaders, state layouts, `.plk` graphs, and `engine_core.pmx` with preserved state, cross-machine determinism, and safe rollback.

### Concrete Interface
- **Swap Points:** Simulation swaps strictly **between ticks** at authoritative `swap_master_tick`; GPU pipelines swap at a frame boundary.
- **4-Tier State Carry-Over (diffing `old.LayoutDesc` vs `new.LayoutDesc`):**
  1. `old.layout_hash == new.layout_hash`: zero-copy (`const`/code-only edits touch 0 state bytes).
  2. **Auto-Derived Thunk:** Field reordering, new fields with defaults, lossless widening (`i16->i32`, `q16->q48`), `@id(n)` renames, and `Pool<T, N_old> -> Pool<T, N_new>` (runtime-checked `active_count <= N_new`).
  3. **Author `migrate` Block:** `migrate from sha256:<old> (old: S1) -> S2 { ... }`, verified pure `Sim` initializing all fields and zero-pads.
  4. **Refusal (`E410`):** Field deletion or narrowing without `migrate` (or explicit `@reset_state`) is rejected, leaving old version running.
- **Lockstep Across Machines:** Authority injects `SwapSchedule { swap_master_tick: M_swap, new_graph_hash }` ahead of `M_swap`. Background workers pre-fetch/compile; all nodes swap at `M_swap`. Any lagging node pauses at `M_swap - 1` until bytes verify, ensuring bit-identical `state_hash` at `M_swap` (`M2`).
- **In-Flight GPU & Rollback:** New pipelines compile off-frame (`TryEnterWriteLock` on `VkPipelineCache`, `docs/rendering/vulkan.md:405`). Old pipelines/buffers/`.pmx` pages enter `RetiredEpochQueue` and free only when Vulkan timeline `>= timeline_val` and all worker epochs pass. Migrations stage into `staging_sim_arena`: any failure discards staging, records `PayloadPin` rejection, and keeps the old version live (`M4`).
- **Self-Updating Core:** Everything except the tiny immutable OS stub (`~4–12 KiB`) lives in `engine_core.pmx`. On core update, `engine_core` returns `ACTION_SWAP_CORE(new_core_hash, world_table_ptr)` to the stub, which maps `new_core.pmx` W^X, calls `core_resume(world_table_ptr)`, and retires the old core.

### Compiler Proofs & Rejection
- **Proved:** Total field coverage, `Sim` purity, zero-pad completeness, budget conformance.
- **Error (`E410`):**
  `E410: breaking layout change in ShapeState (@id(1) pos_x/pos_y -> radius) without migration (slice.puck:7:5)`
  `fix: add migrate from sha256:91ab..40 (old: ShapeState) -> ShapeState { ... } or mark @reset_state.`

### Drivers & Cost
- Serves D3/M4, D10/M2, D7. Cost: temporary `2× SimArena` staging buffer during layout-changing swaps.

### Slice Usage
Edit 1 (`MOVE_SPEED`/`SHAPE_COL`) keeps `layout_hash` -> zero-copy swap; Edit 2 tests auto-migration (`+vel_x`) and `migrate` vs `E410` refusal (`r, angle`).

---

## 8. Code Loader — `.pmx` Container, W^X Mapping, `PuckCall` ABI & Stub

### What It Is
The **code loader** verifies SHA-256 on `.pmx` binaries, maps pages under strict `W^X`, bridges OS/Vulkan ABIs via `PuckCall`, unloads swapped code after epoch/GPU drain, and is launched by an OS-native stub emitted directly with zero C++ tools.

### Concrete Interface
- **Why `.pmx` Over PE DLL / ELF `.so`:** One `artifact_hash` shared across Windows and Linux (`D5`), zero Windows DLL file locks or `DllMain`/loader locks, trivial `VirtualFree`/`munmap` unload, and bundled CPU+SPIR-V+meta.
- **`.pmx` Layout (`112 B` Header + `SectionHeader[N]` × `32 B`):**
  `magic="PMX1"`, `version=1`, `arch=1(x86_64)`, `flags`, `section_count`, `entry_rva`, `total_image_size`, `artifact_hash[32]`, `meta_summary[56]`. Sections: `1=TEXT(RX)`, `2=RODATA(R)`, `3=IAT(R)`, `4=UNWIND(R)`, `5=SPIRV`, `6=META`.
- **W^X Mapping & Relocations:** Verify `SHA-256` (`0.50 µs` in Probe 1) -> `VirtualAlloc(PAGE_READWRITE)` / `mmap(PROT_READ|PROT_WRITE)` -> copy `.text`/`.rodata` (0 text relocs; all `[rip+disp32]`) -> populate `.iat` -> `VirtualProtect`/`mprotect` `.text` to `RX` and `.rodata+.iat` to `R` -> `FlushInstructionCache` + `RtlAddFunctionTable(.unwind)` (Win).
- **`PuckCall` ABI & OS/Vulkan Reach:** System V AMD64 register assignment (`rdi,rsi,rdx,rcx,r8,r9`, `xmm0..7`, `rax`/`rdx` ret, callee-saved `rbx,rbp,r12..r15`, `rsp%16==8`, **no red zone**, `rbp` frame chain, 4 KiB stack probe). Linux calls `libc`/`libvulkan.so.1`/`libwayland-client.so` with `0` thunks; Windows generates `~28 B` `PuckCall <-> Win64` thunks in a shared W^X page (`112 ns` verified round-trip in Probe 1).
- **Minimal Runtime Dependencies (`M6`):**
  - *Windows:* `kernel32.dll`, `user32.dll`, `ntdll.dll`, `bcrypt.dll`, `winhttp.dll`, `vulkan-1.dll` (+ GPU ICD).
  - *Linux:* `ld-linux-x86-64.so.2`, `libc.so.6`, `libdl.so.2`, `libvulkan.so.1` (+ RADV), `libwayland-client.so.0` (or `libX11.so.6`). Zero C++ runtime, zero `.NET CLR`, zero `dxc`.
- **Stub Production & Release:** Compiler directly emits standalone PE32+ (`1,536 B` in `4.50 µs`, Probe 2) / ELF64 stubs importing only OS primitives—zero C++ tools on 2060. Stub verifies `release-policy.bin` + `core.pmx`, maps W^X, runs `core_main`, and is itself a signed `PRL1` entry (`M5`).

### Compiler Proofs & Rejection
- **Proved:** Allowlisted `.iat` imports only, valid RIP-relative offsets within section bounds, stack probes emitted for frames `> 4096 B`.
- **Error (`E450`):**
  `E450: unapproved external import VirtualAlloc in world module slice (slice.puck:12:5)`
  `fix: use static state/budget declarations; OS memory imports are restricted to engine_core.`

### Drivers & Cost
- Serves D8/M6, D5, D3/M4 (`7.10 µs` map+call+unmap). Cost: maintaining tiny PE32+/ELF64 emitters (~400 LOC each) + Windows `~28 B` bridge thunks.

### Slice Usage
Step 1 maps `hello.pmx` via stub to print on Windows/Linux; Steps 2–7 map `slice.pmx` and `engine_core.pmx` identically.

---

## 9. The Language's Semantic Core

- **Types:** `i8..i64`, `u8..u64`, `bool`, `q48` (Q48.16), `q32` (Q32.32), `NonZero<T>`, unit types (`q48<m>`, `q48<s>`, `q48<m/s>`), `f32`/`f16` (`Pres`/`Gpu` only), value `struct`, `vec2..4`, `mat4`, `[T; N]`, `Pool<T, N>`, `Handle<T>`, `RngStream`, `StorageBuffer<T, N>`, `ColorAttachment<Fmt>`.
- **Effects & Memory Model:** Lattice `pure <= sim` and `pure <= pres <= gpu`. Second-class borrows (`in`, `mut`, `out`) pass into calls and **never** store in structs/arrays/returns—zero GC and **zero `'a` lifetime sigils**. Aliasing is checked syntactically at call sites; indexing requires range proof or guard.

### Slice World (`slice.puck`)

```puck
module slice_shape {
    budget slice_budget {
        cpu_state: 64 B, cpu_scratch: 256 B,
        gpu_persistent: 0 B, gpu_transient: 1 MiB,
        tick_ops: 256, pass_ops: 512,
    }
    const DT: q48<s> = 1.0s / 60.0
    const MOVE_SPEED: q48<m/s> = 4.0m/s
    const BOUND: q48<m> = 0.85m
    const SHAPE_R: f32 = 0.12
    const SHAPE_COL: vec4<f32> = vec4(0.20, 0.85, 0.65, 1.0)

    state ShapeState { @id(1) pos_x: q48<m> = 0.0m, @id(2) pos_y: q48<m> = 0.0m, @id(3) rng: RngStream }
    view  ShapeView  { cx: f32, cy: f32 }

    tick step_shape(mut s: ShapeState, in cmd: StickInput, out v: ShapeView) @phase(integrate) @budget(ops: 128) {
        let sx = q48::from_q15(cmd.x)
        let sy = q48::from_q15(cmd.y)
        s.pos_x = clamp(s.pos_x + sx * MOVE_SPEED * DT, -BOUND, BOUND)
        s.pos_y = clamp(s.pos_y + sy * MOVE_SPEED * DT, -BOUND, BOUND)
        v = ShapeView { cx: (s.pos_x / 1.0m) as f32, cy: (s.pos_y / 1.0m) as f32 }
    }

    render_pass draw_shape(in v: ShapeView, out col: ColorAttachment<RGBA8>) @place(gpu) @budget(ops: 256) {
        vertex(vid: u32) -> (clip: vec4<f32>, uv: vec2<f32>) {
            let p = vec2((vid & 1u) as f32 * 4.0 - 1.0, (vid >> 1u) as f32 * 4.0 - 1.0)
            return (vec4(p, 0.0, 1.0), p)
        }
        fragment(uv: vec2<f32>) -> vec4<f32> {
            let d = length(uv - vec2(v.cx, v.cy)) - SHAPE_R
            return if d <= 0.0 { SHAPE_COL } else { vec4(0.06, 0.07, 0.09, 1.0) }
        }
    }
}
world slice_zone(rate: 60 Hz) { use shape = slice_shape }
```

- **Edit 1 (Constant):** `MOVE_SPEED = 8.0m/s`, `SHAPE_COL = vec4(0.95, 0.45, 0.20, 1.0)` -> zero-copy swap (`layout_hash` equal).
- **Edit 2 (State Layout):** Adding `@id(4) vel_x: q48<m/s> = 0.0m/s` auto-migrates; replacing `pos_x, pos_y` with `@id(10) radius: q48<m>, @id(11) angle: q48<rad>` requires:
  ```puck
  migrate from sha256:<prev> (old: ShapeState) -> ShapeState {
      radius = q48::sqrt(old.pos_x * old.pos_x + old.pos_y * old.pos_y),
      angle  = q48::atan2(old.pos_y, old.pos_x), rng = old.rng,
  }
  ```
- **Choices That Matter for M8:** Distinct `state`/`view` + `tick`/`render_pass` keywords; `in`/`mut`/`out` modes without `'a` or `*`/`&`; unified expression syntax (`if`, `vec2`, `clamp`); explicit `@id(n)` tags.

---

## 10. The Bootstrap Compiler in C#

- **Pipeline:** `Source` -> **Lexer/RD Parser** (span IDs) -> **HIR** (`interface_hash` resolution) -> **TypedHIR** (units, effects, 2nd-class borrows, budgets) -> **`PuckIR` (Structured Typed SSA: `If`, `Loop(bound: K)`)** -> **x86-64 + SPIR-V 1.6 Back Ends** -> **`.pmx`/`.plk`/Stub Packer**.
- **Shared `PuckIR`:** Structured control flow emits SPIR-V `OpSelectionMerge`/`OpLoopMerge` directly (with uniformity proofs, forced GPU inlining, VGPR counting `<= 224`) and feeds x86-64 linear-scan regalloc (`PuckCall`, `rel32` jumps, saturating `imul`/`shrd`, RIP-relative `.rodata`/`.iat`).
- **Under 100 ms Edit-to-Binary (`M1`):** Pure query graph cached by content hashes + `CompileInputs` file-fact tracking (`WorldCompiler.cs:187-196`). Recompiling edited `slice.puck` (~50 lines) + relinking `.plk` runs in `~12–18 ms` warm.
- **Old Puck & Forge Knowledge:**
  - *Keep:* single-table constructs (`WorldConstructs.cs:10`), file-fact tracking, units (`dsl.md:1289`), poisoned error sentinels (`DocumentLowering.cs:26`), ISA-grid enums (`ThumbEmitter.cs:7-57`), unbound-label guards (`LabelTable.cs:11-41`).
  - *Avoid:* `JsonNode` mutable DOM IR (`DocumentLowering.cs:16-61`), JSON-pointer `SourceMap`, `WorldDecompiler`, dual operand parsers (`PuckParser.OperandTrees.cs`), `[ThreadStatic]` coercion, string-prefix templates, 4-layer caches + JSON byte-splicers (`WorldCompiledLiterals.cs`), stack-machine lowering (`AgbCartridgeCompiler.cs:786`), non-relaxing short jumps, manual literal `Flush()`, silent double-mark overwrite (`LabelTable.cs:19`).
- **Self-Hosting:** Once the slice holds on all 4 machines, port modules to `.puck` targeting `x86-64` CLI via `compiler_tool.iat` and verify 3-stage bootstrap: `sha256(stage2) == sha256(stage3)`.

---

## 11. Release & Update Model Interface to the Core

- **Signed Binary Manifest (`PRL1`, `< 64 KiB`):** Header (`magic`, `channel_id`, monotonic `seq: u64`, `state_gen_floor: u64`, `stub_hash`, `core_hash`, `world_graph_hash`, `entry_count`, `revoked_count`, `ed25519_sig[64]`), object entries `(hash, size, kind, flags)`, and `revoked_pins[]`. `PayloadPin = sha256(channel_id || state_gen_floor || stub_hash || core_hash || world_graph_hash || sorted_hashes)` (excludes `seq`/`sig`, preventing rollout-bypass per `docs/reference/install-record.md:119-134`).
- **Single Local Policy (`release-policy.bin`):** Adapted from `install-record.md:54-101`—stores `current_pin`, `last_seq`, `state_gen_floor`, `kept_saves_pin`, `revoked_pins`, `rejected_pins`, `proven_pins`, `launch_attempts`, written via temp + `Flush(true)` + `MoveFileExW(WRITE_THROUGH)` / `rename`+dir `fsync`.
- **Channel Interface (3 HTTP/2 Endpoints):** `GET /channels/<name>/head`, `GET /objects/<sha256>`, `POST /channels/<name>/publish`.
- **Single Path & Catch-Up:** Developer edits compile (`< 100 ms`), push missing hashes, publish signed `PRL1`, and every machine (including the author's node) fetches by hash. Stub verifies pinned Ed25519 anchor, merges `revoked_pins` first, verifies SHA-256 while streaming to CAS, backs up saves before `state_gen_floor` bumps, and promotes `PayloadPin` after healthy boot. Joining machines fetch `(world_graph_hash, checkpoint_SimArena, CommandLog[T_c..T_now])`, verify `state_hash`, and fast-forward deterministically into lockstep.

---

## 12. Ending Sections

### (a) Decisions Table

| Decision | Choice | Rejected | Why |
|---|---|---|---|
| **Container** | `.pmx` (OS-neutral `PuckCall` + SPIR-V + meta) | PE DLL / ELF `.so`, WASM | One `artifact_hash` across Win/Linux; zero Windows DLL file locks; native ABI speed. |
| **ABI** | `PuckCall` (SysV regs, 0 red zone) + Win64 28 B thunks | Dual OS `.text` | Preserves 1 SHA-256 cross-OS; 0 thunks on Linux, ~28 B thunk on Windows. |
| **Hash / Sig** | `SHA-256` + `Ed25519` | `BLAKE3`, `P-256` X.509 | Hardware SHA-NI (`0.50 µs` Probe 1); deterministic Ed25519 without ASN.1 bloat. |
| **Stub Build** | Direct PE32+/ELF64 emission in `puckc` | C++ (`cl.exe`/`lld`), NativeAOT | 2060 lacks C++ tools; NativeAOT is multi-MB; direct PE32+ is `1,536 B` in `4.5 µs` (Probe 2). |
| **Compiler IR** | Structured SSA `PuckIR` -> x86-64 + SPIR-V 1.6 | LLVM, QBE, `dxc` | Avoids `dxc` 410 s builds & driver miscompiles; direct `OpSelectionMerge`/uniformity proofs. |
| **Memory** | Flat arenas + `Pool<T, N>` + 2nd-class borrows | GC, Rust `'a` lifetimes | Zero GC pauses; avoids `'a` friction in M8. |
| **Math / GPU** | Q48.16 saturating + GPU presentation-only | Floats in sim, GPU sim | Keeps `state_hash` bit-identical despite NVIDIA/RADV FP differences. |
| **Snapshots** | Triple-buffered `ViewRing[3]` | Mutex/RWLock on `SimArena` | Lock-free 60 Hz sim vs 90/144 Hz frame thread (`M7`). |
| **Policy** | Single atomic `release-policy.bin` + `PayloadPin` | Multi-file JSON policy | Closes crash & rollout-bypass races (`install-record.md:35-55`). |

### (b) The Slice's Pieces and Interfaces (Question 12)

1. **Piece A — Compiler & Packer (`4070`, Windows):** Owns `puckc`, `PuckIR`, x86-64 + SPIR-V 1.6 emitters, `.pmx`/`.plk` packers, PE32+/ELF64 stub emitters. *Interface:* outputs `PMX1`/`PLK1`/stubs importing only allowlisted OS/Vulkan symbols. *Test:* emits `hello.pmx` + `slice.pmx` + `slice.plk`, validates SPIR-V via `vkCreateShaderModule`, runs emitted stub printing `"puck-stub: ok"`.
2. **Piece B — Loader, Platform & Core Runtime (`Steam Machine`, Linux/RADV):** Owns Linux/Win W^X `.pmx` mapper, Win64 thunks, `engine_core.pmx` (`WorldTable`, `SimArena`+SHA-256, `ViewRing[3]`, Vulkan 1.3 swapchain/timeline loop, Wayland/X11 + Win32 input). *Interface:* consumes `PMX1`/`PLK1`, exposes allocator-free `HostVTable`, reports per-tick `state_hash`. *Test:* offline fixture `slice.plk` runs 10,000 scripted `StickInput` ticks verifying clear/draw/motion, `0` frame allocs, and identical `state_hash`.
3. **Piece C — Channel, Manifest & Stub Updater (`2060`, low-end Windows, no C++ tools):** Owns `PRL1` signer/verifier, `release-policy.bin`, 3-endpoint HTTP channel, CAS store, and zero-C++-tool stub bootstrap. *Interface:* serves `/channels/<name>/head`, `/objects/<hash>`, `/channels/<name>/publish`; launches `core_main` via `PuckCall`. *Test:* publishes signed `PRL1`, fetches/verifies/runs on 2060, verifies revoked `PayloadPin` rejection & rollback.
4. **Piece D — Hot-Update & Verification Harness (`Deck`, SteamOS Desktop Mode, `test` channel only):** Owns `SwapSchedule` broadcast/pause, `M_swap` migrations/`E410` refusal, `CommandLog` replay, M1–M8 telemetry (`VK_GOOGLE_display_timing`). Deck never builds or side-loads locally; harness artifacts are built on 4070/Steam Machine and published to the `test` channel so Deck runs purely as a player stand-in. *Interface:* injects `SwapSchedule` into `CommandLog`, verifies `state_hash` across `t=0..9999`. *Test:* 10k-tick trace with mid-run constant & layout swaps via `test` channel asserting identical final hash and Deck frame times.

*Slice Step Mapping:* Steps 1–3 (A + B), Step 4 (A + B), Step 5 (C + D), Step 6 (A + C + D), Step 7 & Measures M1–M7 (all four).

### (c) Experiments Run and Their Results

Measured on Windows 11 (`10.0.26300`, 16 CPUs, `.NET 11.0.101` Release x64, `RTX 4070`, `puck lease` held):

1. **`emit-wx-exec`** ([Program.cs](probes/emit-wx-exec/Program.cs), [results.txt](probes/emit-wx-exec/results.txt)):
   - Command: `puck lease build --holder vnext-core-agy -- dotnet run --project experimental/vNext/design/probes/emit-wx-exec/emit-wx-exec.csproj -c Release`
   - 299 B `PMX1` (75 B `PuckCall` x86-64 Q48.16 + `.rodata` + `.iat` callback) mapped W^X across 3 pages via `Win64 <-> PuckCall` thunks:
     - `sha256_verify_us`: median `0.50 µs`, p95 `0.60 µs`, max `3.30 µs`
     - `wx_map_call_unmap_us_500`: median `7.10 µs`, p95 `8.60 µs`, max `21.10 µs`
     - `direct_puckcall_with_iat_cb_ns_100k`: avg `112.08 ns`

2. **`emit-pe64-direct`** ([Program.cs](probes/emit-pe64-direct/Program.cs), [results.txt](probes/emit-pe64-direct/results.txt)):
   - Command: `puck lease build --holder vnext-core-agy -- dotnet run --project experimental/vNext/design/probes/emit-pe64-direct/emit-pe64-direct.csproj -c Release`
   - Direct C#-emitted `1,536 B` Win64 PE32+ executable (`DynamicBase`, 0 relocs, `kernel32.dll` only, RW->RX payload returning 42):
     - `emit_us_200`: median `4.50 µs`, min `2.60 µs`, max `62.10 µs`
     - `exec_ms_20`: cold `44.42 ms`, median `11.28 ms`, min `10.79 ms`, max `44.42 ms` (`stdout="puck-stub: ok"`, `exit_code=42`)

3. **`vulkan-raw-spirv`** ([Program.cs](probes/vulkan-raw-spirv/Program.cs), [results.txt](probes/vulkan-raw-spirv/results.txt)):
   - Command: `puck lease gpu --holder vnext-core-agy -- dotnet run --project experimental/vNext/design/probes/vulkan-raw-spirv/vulkan-raw-spirv.csproj -c Release --no-build`
   - Dynamic `vulkan-1.dll` on `NVIDIA GeForce RTX 4070` (`vulkan_api=1.4.357`), 162-word (`648 B`) hand-emitted SPIR-V 1.6 compute shader + timeline semaphore (64/64 elements verified):
     - `init_instance_plus_device_ms`: `169.79 ms`
     - `create_shader_plus_pipeline_cold_us_5`: min `21.80 µs`, median `25.20 µs`, max `9965.20 µs`
     - `create_shader_plus_pipeline_cached_us_5`: min `17.20 µs`, median `17.20 µs`, max `19.60 µs`
     - `dispatch_plus_timeline_wait_us`: `236.20 µs`
     - `loaded_gfx_modules`: `vulkan-1.dll`, `nvoglv64.dll`, `nvgpucomp64.dll`, `nvrtum64.dll`, `nvspcap64.dll`, `dxgi.dll`, `amdvlk64.dll`, `amdenc64.dll`, `amdihk64.dll`

- **Needs Steam Machine / Deck (WSL returned `Wsl/E_ACCESSDENIED` in sandbox):** Linux `mmap`/`mprotect` + ELF64 stub execution, RADV SPIR-V compile + VGPR count (`VK_KHR_pipeline_executable_properties`), Wayland/X11 + `evdev` latency, Deck Gamescope `VK_GOOGLE_display_timing` & M1–M7 Desktop Mode measurements, and 2060 Defender check.

### (d) Risks and Open Questions

| Risk / Question | Impact | Cheapest Deciding Test |
|---|---|---|
| **Windows Defender on unsigned emitted PE32+ stub** | False-positive delay/quarantine on 2060 when stub does `VirtualProtect(RX)` + HTTP | Run HTTP-fetching + `.pmx`-mapping emitted PE32+ on 2060 under Defender. |
| **Linux ELF64 dynamic stub complexity & TLS** | `DT_SYMTAB` emission + distro TLS differences (`libcurl` vs embedded BearSSL) | Build 2 KiB `emit-elf64-direct` probe on Steam Machine calling `libc.so.6`. |
| **Linear-scan regalloc on hot `q48`/SDF loops** | Spilling could miss Deck frame budget (`M7`) | Benchmark `PuckIR` x86-64 vs RyuJIT on 50-body fixed-point kernel on Deck. |
| **RADV/ACO VGPR pressure on complex SPIR-V** | Exceeding 256 VGPRs triggers ACO spill bug (`mesa-aco-gradient-spill.md`) | Emit SDF fragment shader via `PuckIR` and read VGPRs on Steam Machine/Deck. |
| **M8 language ergonomics** | Artists/agents stumble on `q48` units or `@id(n)` | Run `M8` test with 3 fresh agents given 1-page syntax sheet. |

---

### Primary References
Vulkan 1.3 & SPIR-V 1.6 Specs; Microsoft PE/COFF & x64 ABI; System V AMD64 & ELF-64 ABI; Intel/AMD x86-64 Manuals; RFC 8032; FIPS 180-4; `docs/reference/{hosting,install-record,dsl}.md`, `docs/rendering/vulkan.md`, `docs/upstream/{mesa-aco-gradient-spill,nvidia-vulkan-spirv-defects,nvidia-turing-resolve-fill}.md`, `src/Puck.World.Server/{WorldTransferEscrow,WorldInstanceHost.Waves}.cs`, `src/Puck.State/ArenaHash.cs`, `src/Puck.Maths/FixedPoint/{SignedFixedPointArithmetic,FixedQ4816.Trigonometry,FixedRateAccumulator}.cs`, `src/Puck.Vulkan/{VulkanMemoryArena,VulkanFramePresenter,Interop/VulkanLogicalDevice}.cs`, `src/Puck.Transpiler/Lowering/DocumentLowering.cs`, `src/Puck.World.Transpiler/{Lowering/WorldDocumentEmitter,WorldCompiler}.cs`, `src/Puck.AdvancedGamingBrick.Forge/ThumbEmitter.cs`, `src/Puck.Assets/LabelTable.cs`.
