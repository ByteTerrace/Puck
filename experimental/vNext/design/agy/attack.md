# Attack on the core design in `core.md`

Target: `core.md` and its probes at `d54c8733cb`. I re-ran the design's three probes on the 4070 and its numbers came back
within noise: map, call and unmap in 6.8 µs, 109 ns per call, a 1,536 B PE that exits 42, and 64 of 64 compute elements
right. My three probes are under `probes/attack-*`; each `results.txt` gives the command, the machine and the output.
**Measured** means run here. **Read** means taken from a specification or a source file. Everything else is inference.

## Defects, most costly to reverse first

### D1. Worlds interleave in only one process. Across machines there is no timeline. (Foundational)

**Breaks:** D1 ("nothing may assume one world per process") and M2.

**Reproduction (read):**
- §1's reads "at `W_b.master_tick <= M` (`< M` for same-tick peers)", messages that "settle in `WorldId` order before
  `M + 1`", and waves on "one master clock" are all barriers inside one process.
- `master_tick` is local to each node (`WorldHeader` 0x88), yet `SwapSchedule` is keyed by `swap_master_tick`. Two machines
  that booted at different times disagree about which tick that is.
- Nothing says what a replica does when a remote view or message for tick M is late. Only waiting keeps the hash, and the
  design never says to wait.
- The escrow destination aborts on its own deadline. Across a network the source can commit while the destination times
  out, so the body ends up in both worlds or in neither.
- An authority transfer "freezes W at tick T" for as long as the network takes. A replay has no network.
- The cited old code is single-host: `WorldInstanceHost.Waves.cs:65-69` orders one host's rows by name, with no outbox or
  inbox, and `WorldTransferEscrow.cs:95-353` holds wire records, with no freeze and no reservation nonce.

**Fix:**
- Each `connect` declares `lag: k` ticks. Each cross-world view or `PortMsg` is an input, logged in the receiver's
  `CommandLog` and delivered at the sender's `local_tick + k`.
- A replica runs tick t only when every input for t is present. It stalls; it never guesses.
- `SwapSchedule`, the escrow phases and authority transfers are keyed to the world's `local_tick` and logged as inputs.
- Only the source authority can abort. The destination holds its slot until it hears commit or abort.
- `WorldHeader` stays local. The wire carries `(world_id, epoch, local_tick, layout_hash, SimArena bytes)`.

### D2. One `view` construct serves two incompatible readers. (Foundational)

**Breaks:** D1, D10 and M2.

**Reproduction (read):**
- `view ShapeView { cx: f32, cy: f32 }` is the presentation snapshot, kept in a triple-buffered `ViewRing[3]` where the
  newest copy wins.
- The same construct is the only thing that crosses a world boundary ("Only `in view` reads … cross world boundaries", §1).
- A simulation reader needs one exact tick and SimSafe types. A triple buffer cannot keep tick M−1 when the writer runs at
  240 Hz and the reader at 60 Hz. Across machines, which copy is newest depends on arrival.
- The ABI `tick_fn(SimCtx*, state, inputs_ro, view_out)` has no parameter for peer views.

**Fix:**
- `view` is presentation only: floats allowed, newest wins, never read by `Sim` code.
- A new `pub` construct holds SimSafe types, derives from hashed state, and lives in a ring indexed by tick, `lag + 1`
  deep. Rules read it through a declared `in` parameter.
- E101 also rejects a simulation read of a `view`.

### D3. The self-updating core does not handle its threads, the callbacks the OS holds, or its own state. (Foundational)

**Breaks:** D3 and D7.

**Reproduction:**
- §7: `engine_core` "returns `ACTION_SWAP_CORE` … calls `core_resume(world_table_ptr)`, and retires the old core". That
  covers only the thread that returns. The worker, frame and simulation threads are still in old code, and no safe point
  is named where they stop.
- The OS and drivers hold pointers into old code: the `WndProc`, the Vulkan debug messenger, Wayland listeners.
  **Measured:** a second `wl_proxy_add_listener` on the same proxy returns `-1` ("proxy … already has listener",
  `attack-elf-dlopen/wl_listener.py` under WSLg). A Wayland callback can never be re-pointed, so unmapping the old core
  leaves it dangling.
- `world_table_ptr` points at structures the old core lays out (`WorldHeader`, rings, Vulkan handles). They have no
  `LayoutDesc` and no migration, though "the core itself is written in the language".
- If the new core changes the schedule or the hash, the change must land on the same tick everywhere. Core updates bypass
  `SwapSchedule`.

**Fix:**
- OS and driver callbacks target a trampoline page that the stub owns and never unmaps. It jumps through a slot the swap
  rewrites.
- Each core thread passes through a core-owned safe point that checks an epoch. The swap waits until all are parked.
- The core's persistent structures are `state` with `@id` tags in a core arena, so the carry tiers and E410 apply to them.
- A core swap that touches simulation goes through `SwapSchedule`.

### D4. The same-tick swap has no prepare, acknowledge or abort step. (Costly)

**Breaks:** D3, M4 ("the old version keeps running after a … failure"), M5 and M2.

**Reproduction (read, §7):**
- The authority "injects `SwapSchedule` ahead of `M_swap`"; "any lagging node pauses at `M_swap - 1` until bytes verify".
- A failure on one machine only is never resolved: `vkCreateGraphicsPipelines` fails on RADV, the commit charge is
  refused, or the fetch never ends. That machine pauses forever, or the other three move on. The world stalls or forks.
- A runtime refusal, such as the `Pool` shrink check `active_count <= N_new`, happens on every machine alike, and all keep
  the old version. But the channel's head still names the refused release, so M5 ("runs only what the channel published")
  is false and a machine that joins later fetches the refused graph.

**Fix:** two phases.
1. **Prepare.** Fetch, verify, map, compile pipelines, check the driver's statistics (D10), commit arena pages, then
   acknowledge `(graph_hash, ready)`.
2. **Commit.** The authority logs `SwapSchedule{local_tick, graph_hash}` only once every replica has acknowledged.

After commit, only deterministic outcomes remain (the migration or a refusal), the same everywhere and logged. The world
reports `accepted(graph_hash, tick)` or `refused(graph_hash, reason)` to the channel, and joiners take the accepted graph.

### D5. A budget bounds one world at compile time, not a node at run time. (Costly)

**Breaks:** D9 and M3.

**Reproduction:**
- **No allocation after boot contradicts hot update.** §6 does "**one** `VirtualAlloc`/`mmap` for CPU arenas and **one**
  Vulkan `DeviceMemory` pool allocation", and the slice "allocates `0 B` post-boot". §7 needs new code pages, a
  "`2× SimArena` staging buffer", new pipelines and a resized arena on every update. No budget declares any of them.
- **No node bound.** Worlds arrive at run time as players cross, up to `MAX_WORLDS = 64`. Each is capped only by the
  profile (64 MiB of CPU state, 4 GiB of GPU memory), and no admission check counts them against the node.
- **No world bound.** `world slice_zone(rate: 60 Hz)` declares no budget. E350 compares against the `deck` profile, though
  the charter says "a world declares its budget".
- **Outside memory (measured, `attack-vk-env`).** On the 4070, private bytes go from 8.1 MiB to 88.0 MiB through
  `vkCreateInstance`, `vkCreateDevice` and 21 pipelines created and destroyed; on lavapipe, from 81.6 to 387.8 MiB at `vkCreateDevice`. Threads
  go 8 → 16 and 10 → 44. Against a declared 64 B + 256 B + 1 MiB, M3's "measured peak stays inside it" cannot pass.
- **On Linux a reservation is not memory (measured).** Two anonymous 6 GiB `mmap`s succeed in WSL, which has 7.8 GiB of RAM
  and 2 GiB of swap.

**Fix:**
- `node budget { worlds: N, per_world: <profile>, code: X MiB, staging: Y MiB }`, reserved whole at boot.
- Each graph's composed budget is committed at prepare (D4). On Windows that is where the commit charge can fail; on Linux,
  `MAP_POPULATE` or a touch of every page makes it fail there, never mid-run.
- The escrow Reserve phase admits an arriving world against what the node has left. A refusal is a deterministic event in
  the zone.
- M3 states two numbers: our proved bound, and a declared allowance for outside memory, measured per machine at boot.

### D6. Fixed-point multiply has three different definitions. (Costly)

**Breaks:** D10, and every migration result and replay hash recorded before it is settled.

**Reproduction:**
- **The design says:** "saturating ties-to-even … derived from `SignedFixedPointArithmetic.cs`", clamped to
  `[i64::MIN+1, i64::MAX]`.
- **Old Puck does (read):** ties to even, then "wrapping the rounded product to the signed carrier"
  (`SignedFixedPointArithmetic.cs:200-201`). Nothing clamps.
- **The design's probe emits (measured):** `add rax,0x8000; adc rdx,0; shrd rax,rdx,16`, which rounds half up and wraps.
  `attack-win64-boundary` T3 runs those exact bytes:

| Inputs | Emitted | Design's rule | Old Puck |
|---|---|---|---|
| 0.5 ulp tie | 1 | 0 | 0 |
| −1.5 ulp tie | −1 | −2 | −2 |
| 2^24 × 2^24 | 0 | `i64::MAX` | 0 |
| 1M random pairs | — | 39,728 differ | 38 differ |

The C# constant folder would be a fourth version, so making a subexpression constant would change the result. The "~3–4
cycles" for saturation is unmeasured: no probe saturates.

**Fix:** pick one normative rule now (ties to even, then saturate or trap). Keep one reference evaluator in the compiler,
used by the folder and by a gate that compares emitted code with it. T3 is that gate, and it fails today.

### D7. A product cannot be named by the hash of bytes that contain its own hash. (Costly once products exist)

**Breaks:** D5 ("named by the hash of its bytes") and M5 (verify while streaming).

**Reproduction:** §2 defines `artifact_hash = sha256(pmx_bytes_with_hash_zeroed)` and stores it in the header
(`emit-wx-exec/Program.cs:159-165`), while §11 verifies "SHA-256 while streaming to CAS". **Measured (T4):**
`sha256(file) = B5BF…` against `artifact_hash = F723…`. They can never match, so a streaming verifier must know each format
and zero bytes 24..56 first: a second path for every kind of object.

**Fix:** never embed a self-hash. The name is `sha256(file)`; the loader already knows it, having fetched by it.

### D8–D16. Local defects

| # | Defect (driver broken) | Reproduction | Fix |
|---|---|---|---|
| D8 | The Win64→PuckCall thunk loses `xmm6–15`, silently corrupting the OS or driver code that called in (D8). "~28 B" covers only ≤4 integer arguments. | **Measured, T1:** the design's thunk, byte for byte, returns xmm6 as `0x0`; the fixed thunk returns `0x1122334455667788` and is 229 B, not 27. Microsoft x64 ABI: RBX, RBP, RDI, RSI, RSP, R12–R15 and XMM6–XMM15 are nonvolatile. SysV AMD64 ABI Fig. 3.4: every xmm register is caller-saved. | One thunk per signature, generated from the import's declared type. Inbound thunks save rdi, rsi and xmm6–15. Outbound thunks move stack arguments (SysV from the 7th, Win64 from the 5th after 32 B of shadow space) and floats (positional `xmm0–3` on Win64, packed on SysV). **Measured:** 4.8–7.5 ns per round trip. |
| D9 | The emitted SPIR-V is invalid. Piece A's check ("validates SPIR-V via `vkCreateShaderModule`") cannot catch it (D7). | **Measured:** `spirv-val --target-env vulkan1.3`: "Interface variable id <17> is used by entry point 'main' … but is not listed as an interface". Lavapipe returns `VK_ERROR_UNKNOWN` (−13); NVIDIA accepts it. SPIR-V 1.6, OpEntryPoint: since 1.4 the interface covers "all global variables referenced by the entry point's call tree". | Gate every `.spv` on `spirv-val`, or our own port of its rules, before publishing. List the StorageBuffer in the interface; the fixed form passes. |
| D10 | "Proofs" that only the driver or the machine can answer: "VGPR <= 224", `@place(auto)` "vgprs <= 128", and `tick_ops` standing for time (D7, D11). | SPIR-V has no registers. **Measured:** the count exists only after compiling, via `vkGetPipelineExecutableStatisticsKHR` ("Register Count=16" on the 4070); lavapipe lacks the extension. An op is not a Deck millisecond. | Estimate live values at compile time. Check the driver's statistic at prepare (D4) and refuse that device with a reason. Calibrate ns per op per profile and call the time bound measured, not proved. |
| D11 | Rules with disjoint `mut` sets run in parallel and both `emit` into the one hashed outbox, in thread order (M2). | §4 "Disjoint `mut` rules run in parallel"; §3 `state_hash` includes `active_outbox`. | One outbox segment per rule, fixed in `.plk`, merged in schedule order. |
| D12 | The float rule contradicts the slice (D10). E201 forbids `f32` in tick rules, yet `step_shape` writes `(s.pos_x / 1.0m) as f32`, and `pure <= sim` admits pure float helpers. | §4 E201 against §9's slice. | Taint: in `Sim`, an `f32` may reach only `view` outputs. No `f32 → q48` in `Sim`; a `pure` that uses floats is `pres`. |
| D13 | The M6 dependency list is wrong (M6). | **Measured:** Vulkan added **40** native DLLs on Windows (the AMD iGPU ICD `amdvlk64.dll` among them) and **43** shared objects on Linux, among them `libstdc++`, `libLLVM`, `libicuuc`, every Mesa ICD and the implicit layer `VK_LAYER_MESA_device_select`. So "zero C++ runtime" is false at run time, and `ldd` shows RADV itself links `libLLVM` and `libstdc++`. `bcrypt.dll` has no Ed25519 (`"ED25519"` → `0xC0000225`; it offers RSA, ECDSA, DSA, ML-DSA). Linux lists no HTTP or TLS library, yet §11 uses HTTP/2. No stick library is listed for Windows. | M6 becomes "the process loads X (measured per machine); we call Y". Ed25519 and SHA-256 written in the language, in the stub. HTTP/1.1 over sockets: hashes and signatures give integrity. A stated implicit-layer policy (`VK_LOADER_LAYERS_DISABLE=~implicit~` in Desktop Mode; Gamescope needs its WSI layer). |
| D14 | §12(c)'s numbers do not measure what they claim (M1, M7). | **Measured:** never-seen SPIR-V compiles in **2.1 ms** median (8.5–10.4 ms first), not "cold median 25 µs"; the design compiled the same words five times, so four were driver-cache hits. The "112 ns" is not the boundary: the same chain costs **4.8–7.5 ns**, or **8.4 ns** ending in managed code (T2). The rest is that probe's harness; I did not isolate it. `VK_GOOGLE_display_timing`, which §5 and Piece D need, is **absent** on NVIDIA Windows; `present_id`, `present_wait(2)` and `EXT_present_timing` are present. The 12–18 ms compile is unmeasured, and .NET takes **44 ms** median just to start a process (T8). | Correct the table. The compiler is a resident process that watches files. Present timing uses `VK_KHR_present_id`/`present_wait`, or `VK_EXT_present_timing` where available; check RADV. |
| D15 | `.pmx` has no writable or data-import section, so a callback with no user-data argument cannot find its context, and no thread-local storage is usable on both OSes. Examples: `HandlerRoutine(DWORD)`, an X11 `XErrorHandler`, POSIX signals (D8). | §8's sections: TEXT, RODATA, IAT, UNWIND, SPIRV, META. | A data import: an `.iat` entry holding the address of one writable root cell owned by the stub. Images stay read-only, so no hidden globals ride a swap. |
| D16 | Smaller gaps. **Handles** are stamped "by owning world" through the type, which cannot tell two instances of one zone module apart. **Win32 messages** reach only the window's creating thread, and DefWindowProc's modal sizing loop blocks it; no thread is named to pump them. **ISA:** no baseline for the one `.text`. **`DT = 1/60`** is a module constant, so a 30 Hz world reusing the module runs at the wrong speed. **`RtlDeleteFunctionTable`** before unmapping is never mentioned. | §1, §5, §8, §9. **Measured:** the 4070 has SHA-NI and AVX-512; Intel desktop parts before Rocket Lake lack SHA-NI, and the 2060's CPU is unknown. | Handles never cross worlds: `PortMsg` and `pub` reject `Handle`. A platform thread owns window and input; the frame thread only presents. Target x86-64-v3 with CPUID dispatch for SHA-NI. Use `ctx.dt`. The retire queue deletes the function table too. |

Several claims about old Puck are wrong (read): `ArenaHash` caches per row under a 64-bit XXH3/SplitMix hash, not per 4 KiB
SHA-256 block; `hosting.md:292-308` uses `VK_GOOGLE_display_timing` only to read the refresh period; `dsl.md` has no
`q48<m>`; the 16 KiB groupshared rule is an occupancy cliff (`docs/rendering/sdf/performance.md:161`), not an upstream
defect; and the `&&` short-circuit defect was seen under D3D12 HLSL (`nvidia-turing-resolve-fill.md:12`). None breaks the
design, but its "derived from" overstates what old Puck proved.

## The scenarios, step by step

### S1. A player world crosses into a zone on another machine

Setup: the Deck is the authority for `W_p` and feeds its sticks; the 4070 holds `W_zoneA`; the Steam Machine holds
`W_zoneB`. Each world is replicated in lockstep wherever it is shown.

1. **Tick t.** `W_p.step` reads `StickInput` from the `CommandLog` and writes `ShapeView` (f32). `W_zoneA` must read the
   player's position, but only `view` crosses, and here it holds floats (fails, D2). The 4070 needs `W_p`'s tick t−1 before
   it runs `W_zoneA` tick t, and how it gets it, or waits for it, is unstated (D1). Shape change: links need a `lag`.
2. **Portal.** `W_zoneA` sends `W_zoneB` a transfer `PortMsg`. "Settle before M+1" is a one-process barrier; the delivery
   tick follows the network (fails, D1).
3. **Reserve.** `W_zoneB` takes a slot with a deadline, which can race the source's commit (fails, D1).
4. **Detach and commit.** `WorldMobilityIdentity{epoch+1}` and `unconsumed_dt` cross. If `W_p`'s authority moves too, the
   design ships `(WorldHeader, SimArena, CommandLog_tail)`, but `WorldHeader` holds local pointers at 0xA0–0xC8 (fails), and
   the freeze is not logged (D1). A `Handle<Entity>` from `W_zoneA` still type-checks in `W_zoneB` (D16).
5. **Hashes hold.** `state_hash` covers only `SimArena` and the outbox, so `auth_pk`, `auth_epoch` and `AUTH` stay out and
   the hash is equal across the transfer. Each world equals its replay if, and only if, every cross-world input is logged
   (D1). One more E-rule must forbid rules from reading `ctx.authority`.

With D1 and D2 fixed, a second world fits without a change of shape: the `WorldTable` gains a slot, and links gain `lag`
and `pub`.

### S2. A hot update on four machines in the middle of a run

- **A constant.** The new `.pmx` and `.plk` are fetched, and pipelines compile off the frame (**2.1 ms** on the 4070; elsewhere
  unmeasured). The swap lands on its tick and copies 0 bytes, since `layout_hash` is equal. Frames in flight keep the old
  pipeline until the timeline passes them (`RetiredEpochQueue`). This works. Gap: the schedule's lead time is unstated, and
  it sits inside M1 (S4).
- **A field added, two reordered.** The `@id` diff derives a tier-2 migration into the staging arena, the same on every
  machine. Gaps: the 32 → 40 B arena and its staging were never reserved or budgeted (D5). `ShapeView` can change shape while
  the frame holds an old slot, so slots need a `graph_hash` tag and the old pipeline set must outlive them. Other worlds
  reading this one's `pub` were compiled against the old interface hash, so one `SwapSchedule` must name every affected
  world, perhaps on several machines (D2).
- **A change that cannot be carried.** E410 refuses it before publication, in wording that states the fix. That is right.
  A runtime refusal (the `Pool` shrink) leaves the channel's head unrun (fails, D4).
- **A slow machine.** It pauses before the swap tick. If it is the Deck and it supplies the commands, every replica waits:
  deterministic, but it counts in M1. If its bytes never arrive, or compiling fails only there, nothing resolves it (D4).
- **The old version keeps running** after a compile-time refusal, but not after a failure on one machine (D4).
- **The core updating itself** fails (D3): worker threads, the `WndProc` and Wayland listeners, the core's own layout, and
  the lockstep switch.

### S3. Modules up to the budget, then one more

Every module load is a new `.plk`, so the extra module is composed at publish time and E350 refuses it with the sum, the
ceiling and a fix. There is no run-time load path, and E450 keeps allocators out of world modules. Both are right. What
breaks: E350 compares against the profile, not the world; arriving worlds skip composition; and the update itself
allocates (D5). Wanted: the composer refuses against the world's own `budget` at compile time, and the node refuses at
Reserve time with "node `deck-01` has 12 MiB of world state left; `player_7` declares 64 MiB".

### S4. Edit to pixels on four machines, against 2 s

| Stage | Number | Basis |
|---|---|---|
| Compile `slice.puck` and relink | 12–18 ms | design; unmeasured, no compiler exists |
| …as a process per edit | ≥ 44 ms before any work | measured, T8 |
| Hash and Ed25519 sign | < 0.2 ms | SHA-256 measured (0.5 µs); signing inferred |
| Publish objects and `PRL1` on the LAN | 1–5 ms | inferred |
| Machines notice the new head | **unbounded** | §11 has only `GET /head`, with no polling period |
| Fetch: three wired, the Deck on Wi-Fi | 1–5 ms; 5–30 ms | inferred |
| Verify and map | ≈ 8 µs | measured |
| Pipeline from never-seen SPIR-V | 2.1 ms (first 8.5–10.4 ms) on the 4070; RADV, 2060, Deck unknown | measured on the 4070 |
| `SwapSchedule` lead time | **unstated** | §7 |
| Swap to the next tick | ≤ 16.7 ms | 60 Hz |
| Tick to pixels in FIFO | 17–50 ms | inferred, 1–3 frames |

The bounded stages sum to about 0.1–0.25 s; the two unbounded ones decide M1. Fix: `GET /head` long-polls until the head
changes, and the lead time is the slowest prepare acknowledgement plus one round trip (D4). An edit on the Deck needs a
compiler elsewhere, since §12 forbids the Deck to build, and who compiles it is unstated.

### S5. The stub without C++ tools, and the stub updating itself

- **Produced: holds.** The design's 1,536 B PE32+ runs (re-run). **Measured:** `attack-elf-dlopen` writes a 4,608 B ELF64
  ET_EXEC from C# with no linker (`PT_INTERP` ld-linux, `DT_NEEDED libc.so.6`, six `R_X86_64_GLOB_DAT` imports). Under WSL it
  runs through ld.so, `dlopen`s `libvulkan.so.1`, creates an instance, finds one device and exits 0. That settles the
  design's ELF risk for glibc 2.39. ELF imports are relocations, so "0 relocs" holds only for the PE.
- **Released: holds.** `stub_hash` is in `PRL1`. The stub must carry its own Ed25519, since `bcrypt` has none (D13).
- **Self-update: unstated.** §7 calls the stub "immutable"; M5 calls it a released product. The stub sits in the call chain
  (`ACTION_SWAP_CORE` returns into it), so replacing it means a process restart. Windows can rename a running `.exe` but not
  overwrite it; Linux can rename over it. Fix: fetch and verify the new stub, rename it in, checkpoint, and resume through
  the join path (checkpoint plus `CommandLog` fast-forward). Measure the gap, and state that this is the one update that is
  not hot.

### S6. The native boundary

- **Linux loader.** A static or raw-syscall image has no ld.so to satisfy Mesa's glibc dependencies. The design's dynamic ELF
  is right and now measured (S5). Mesa brings 43 shared objects, a C++ runtime among them (D13).
- **Foreign threads.** Device creation added threads: 8 → 16 on the 4070, 10 → 44 on lavapipe. The design passes `SimCtx*`
  explicitly and uses no thread-local storage. That is right, and callbacks with user data work (`pUserData`,
  `GWLP_USERDATA`, Wayland `data`). Callbacks without it cannot find context (D15), and inbound thunks corrupt xmm6–15 (D8).
- **Red zone.** "No red zone" is right: the Win64 ABI treats memory below RSP as volatile, and Linux signal delivery skips
  only 128 B.
- **MXCSR.** Unstated, and harmless to integer-only simulation. Both ABIs make its control bits callee-saved, so
  presentation code that sets FTZ/DAZ must restore them before returning or calling out.
- **64 KiB granularity (measured).** A 12 KiB image reserves 64 KiB, and allocating in its tail fails with error 487 (T6). One
  region per image costs 64 KiB of address space, which is harmless. Better to suballocate code from one region reserved near
  the stub: thunks stay in `rel32` reach, and `VirtualProtect` still works page by page.
- **Unwind.** `RtlAddFunctionTable` is stated; deleting the table is not (D16).

### S7. Where Windows and Linux could hash differently

| Source | What in the design rules it out | Holds? |
|---|---|---|
| Layout, alignment, endianness | The compiler defines the layout (not C): `min(8, size)` alignment, little-endian, recorded in `LayoutDesc` | yes |
| Padding, uninitialised bytes | Zeroed padding, zeroed OS pages, `SimScratch` reset | yes |
| Calling convention | One `.text` for both OSes; thunks only at the OS edge, never on the simulation path | yes |
| Floats reaching state | E205 for state, but E201 contradicts the slice | partly (D12) |
| Rounding | — | no: spec, emitter and folder disagree (D6) |
| Iteration order | Pools by index, rules by the DAG | no: outbox under parallel rules (D11), delivery across machines (D1) |
| Timing | Wave order within one node | no: across nodes (D1) |
| CPU features | — | not a hash difference, but a `.text` built for one machine can fault on another (D16) |
| Stale hash cache | Dirty-block cache, plus one block re-checked each tick in turn | yes, given memory safety |

## What to keep, whichever design is chosen

- **One `.text` for every OS.** One internal ABI (SysV registers, no red zone, explicit context pointer) with thunks only at
  the OS edge gives one `artifact_hash` across Windows and Linux. Linux needs no thunks, and the boundary costs 5–8 ns.
- **A stub emitted directly.** PE32+ and ELF64 come straight from the compiler with no C++ tools, and both now run. The ELF
  is dynamic, so Mesa loads.
- **State carried by rule.** Stable `@id` tags, an embedded `LayoutDesc`, four carry tiers, E410 refusing before
  publication with the fix in its wording, migrations as pure `Sim` code in a staging arena, and `SwapSchedule` in the
  `CommandLog` so a replay crosses the update.
- **Integer-only simulation.** Fixed-point state and presentation-only GPU work rule out the largest class of differences
  between machines.
- **Safe retirement.** A `RetiredEpochQueue` on timeline semaphores, pipelines compiled off the frame, and an explicit list
  of what the frame thread may never do.
- **Budgets composed by rule.** Persistent costs sum, transient costs take the maximum after interval colouring, and world
  modules get no allocator (E450).
- **Basics.** Errors with a `fix:` line; structured SSA shared by the SPIR-V (`OpSelectionMerge`/`OpLoopMerge`) and x86 back
  ends; one atomic `release-policy.bin`, with `PayloadPin` excluding `seq` and `sig`.

## What I could not test, and what the lead should run

- **Steam Machine and Deck (real RADV).** On the 4070, run `dotnet run --project
  experimental/vNext/design/probes/attack-elf-dlopen -c Release -- <dir>`, copy the ELF to `/tmp/puck-elf-stub`, `chmod +x`,
  and run it. Expect `count>=1`; its shared-object list is SteamOS's M6 answer, and it checks glibc 2.41 (inferred to work).
  Run `attack-vk-env`, which also builds for Linux (I built it for `net10.0` in WSL), for RADV's cold pipeline times, its
  `VK_KHR_pipeline_executable_properties` VGPR statistics, and whether `VK_GOOGLE_display_timing` and `present_wait` exist.
- **The 2060.** How Defender treats an unsigned emitted PE that calls `VirtualProtect(RX)` and opens sockets; whether its
  CPU has SHA-NI; Turing's pipeline times.
- **Not built.** Emitted code that opens a window and swapchain; a `WndProc` through the fixed thunk; Ed25519 in the
  language, and the stub's real size against the claimed 4–12 KiB; an HTTP fetch; M1 across four machines.
- **Needs a compiler first.** The 12–18 ms compile, linear-scan cost on q48 loops, and the M8 syntax test.
