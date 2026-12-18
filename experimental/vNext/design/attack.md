# Attack on Puck vNext Core Proposal

**Target:** [`core.md`](core.md) (`bb5e44a591`). **Host:** Windows 11 Build 26300 x64, .NET 10.0.16 runtime / 11.0.101 SDK, RTX 4070 (`621.47`, Vulkan `1.4.357`) + AMD Radeon Graphics (`1.4.315`), Vulkan SDK `1.4.363.1`, load `3.3% CPU`, `12.6 GiB` free RAM.

`core.md` chooses strong foundations—atomic whole-plan generations, closed `PIC1` code, tag-ordered hashing, and a tiny resident gate—but 14 concrete defects (5 foundational, 5 costly, 4 local) break cross-world authority, live core updates, stub self-update, budgets, ABI/determinism proofs, and Vulkan/SPIR-V compliance.

---

## 1. Defects (Ordered by Cost to Reverse)

### Foundational

#### D1. Synchronous tick-coupled crossing and missing `links` state in `World` / `SIM1`
- **Breaks:** Driver 1 (Players are worlds), M2 (Determinism), Scenario 1.
- **Reproduction:** `§1` (lines 14–15) requires synchronous world edges to read `n-1` at tick `n` (`"Missing cut stalls that group"`), and runs `A->B` crossing as `"At T... prepare from T-1... Before stepping T"`, assuming three independently booted peer worlds (`P`, `Zone A`, `Zone B` on another machine) share one global tick `T` (`T_A == T_B == T_P`), while **`P`'s writer** decides `commit` or `abort` as `A` and `B` `"block on unknown decision"` (no lease timeout, contradicting `"Reservations are bounded"` and old Puck `src/Puck.World.Server/WorldTransferEscrow.cs:1242`, where `lease.DeadlineTick` bounds every reservation). Meanwhile `World{..., Port[] links}` (`§1` line 11) puts dynamic links outside `PLN1` (`§2` line 28) and omits `Port[] links` and routing tables from `SIM1` instance zero (`§3` line 40).
- **Cost to reverse:** **Foundational** — changes `World`, `Port`, `Cut`, `PLN1`, and `SIM1` together.
- **Fix:** Deliver cross-world `Sample`s asynchronously at receiver `Cut.samples` ticks (`§4` line 48) with per-edge tick mapping; bound every destination reservation in `B` by `deadlineTick`; let `A` coordinate the escrow and `B` fence stale `custodyEpoch`; move dynamic `Port[] links` into reserved instance-zero state hashed by `SIM1`.

#### D2. Resident Gate ABI (`0/1`–`0/7`) cannot support live core (`Role 2`) updates
- **Breaks:** Driver 3 (Hot update), Driver 6 (Engine is node), M4, Scenario 2.
- **Reproduction:** `§7` line 85 promises live `Role 2` core swaps keeping OS callbacks on resident gates and draining workers before unmapping code. Yet `§12` lines 209–218 define only `0/1`–`0/7` and `2/1 enter`:
  1. **No thread-spawn gate:** `CreateThread`/`pthread_create` take raw code addresses; swapping Role 2 unmaps pages under running worker/input threads.
  2. **No OS callback trampoline:** Win32 `WNDCLASSEXW.lpfnWndProc` stores a native pointer in `user32.dll`; `0/3 resolve` only imports OS symbols and defines no resident trampoline dispatching through the active Role 2 pin.
  3. **Undefined `persistent` migration:** `§12` line 224 gives Role 2 `Span persistent, Span previous`, yet Role 2 has no `LAY1` layout, no `2/2 migrate`, and `REL1` (`§11` line 166) carries only one `plan:D` and `transition:D`.
- **Cost to reverse:** **Foundational** — `§7` freezes Gate `abi=1`; missing gates force full stub restarts for core edits.
- **Fix:** Add `0/8 register_callback(kind, gen, op) -> trampoline` and `0/9 spawn_worker(gen, op, arg) -> Handle` with stub-managed pin refcounts blocking `VirtualFree`/`munmap` until zero; add per-role `(role, oldPlan, newPlan, migrateOp)` entries in `TRN1` and a Role 2 `LAY1`.

#### D3. `SIM1` hashes `term`, breaking M2 across authority moves, and underspecifies instance zero
- **Breaks:** Driver 10 (Determinism), Driver 1, M2, Scenarios 1 & 6.
- **Reproduction:** `§3` line 40 hashes `term` inside reserved instance zero. `§1` line 16 increments `term` on authority handoff, whereas replaying the same `Cut` input trace starts at `term=1`. Post-handoff replicas and single-machine replays therefore produce unequal `SIM1` hashes. Additionally, `§3` omits canonical sort keys for `grants, pending events, transfer records, outbox, cursors`, omits zero-on-free rules for vacated bounded-pool slots (`§3` line 38), and omits a binary schema for `LAY1.type` (`D type`).
- **Cost to reverse:** **Foundational** — redefines `SIM1`, `LAY1`, and checkpoints.
- **Fix:** Move authority/transport fields (`term`, writer key, retry metadata) out of `SIM1` into `LOG1`/checkpoints; specify canonical sort keys for all instance-zero collections, zero-on-free (or skip) for unused pool slots, and a binary `TYP1` descriptor format.

#### D4. `LAY1` omits retired-tag lineage, risking silent corruption on tag reuse or field swap
- **Breaks:** Driver 3 (Hot update), M4, Scenario 2.
- **Reproduction:** `§3` line 36 states `"Deleted tags stay retired in the lineage"`, yet `LAY1 = "LAY1" size,align,[path,tag,D type,offset,count,stride,D default]` stores no `parentLayout`, no `retiredTags`, and no field-name anchor. Deleting `x#2 : u32` in release `N+1` and adding `y#2 : u32` in `N+2`—or swapping tags `#1`/`#2` on two `fx` fields—looks valid to `N+1 -> N+2` diffing and silently corrupts state.
- **Cost to reverse:** **Foundational** — changes `LAY1`, `MOD1`, and channel chain validation.
- **Fix:** Record `parentLayout:D` and `[retiredPath, retiredTag]` (or per-module monotonic `nextTag`) in `LAY1` and `MOD1`, verify monotonicity across `REL1.parent` on publish, and bind field names in migration provenance checks.

#### D5. Stub self-update deadlocks on `minGate` bumps and lacks Windows replacement protocol
- **Breaks:** Driver 4 (Release model), M5 (stub is a released product), Scenario 5.
- **Reproduction:** `§11` line 174 claims `"Running node stages a new stub under a new name. Verified old stub launches it on next start with a health handshake, retaining last good on failure"`, yet `§12` has **no Gate op** to stage a stub, `2/1 enter` returns only `0 resume | 1 stop`, and no install-record schema exists (`docs/reference/install-record.md:300`). On Windows a running `.exe` cannot overwrite itself in place, and if `REL1.minGate` (`§11` line 165) exceeds the running stub's Gate ABI, `0/5 stage` cannot even load Role 2 to learn about the update.
- **Cost to reverse:** **Foundational** — modifies `REL1`, Gate ABI, and stub boot layout (`src/Puck.Launcher.Stub/Program.cs:5`).
- **Fix:** Define an atomic `INST1` install record, versioned `stubs/<digest>/stub(.exe)` dirs, `0/10 stage_stub(REL1)` + `2/1` exit code `2` (restart into staged stub), inherited-pipe health handshake before committing `INST1.current`, and a direct stub-only self-update check before `minGate` gates Role 2.

---

### Costly

#### D6. Missing Windows x64 stack probing, `IDIV` overflow trap, and negative `fx` tie-breaking
- **Breaks:** Driver 8 (Native codegen), Driver 10 (Determinism), M2.
- **Reproduction:**
  - **Probe [`attack-abi-stack`](probes/attack-abi-stack/results.txt):** Windows lazily commits thread stacks via a 4 KiB `PAGE_GUARD` ([Windows x64 Stack Usage](https://learn.microsoft.com/en-us/cpp/build/stack-usage)). Emitted PIC x64 subtracting `0x20000` (128 KiB) without 4 KiB probing crashed the child with **`0xC0000005` (`-1073741819`)**; a 4 KiB `test [rsp], eax` loop exited **`42`**. Neither stack probing nor `endbr64` (CET IBT) appears in `§8` or `ThumbEmitter`/`Sm83Emitter` (`§10` line 159).
  - **Probe [`attack-abi-stack`](probes/attack-abi-stack/results.txt):** `idiv r8` on `(fx.MaxValue << 16) / 0.5fx` traps with hardware `#DE` (CLR child exit **`0xE0434352`**; native `STATUS_INTEGER_OVERFLOW`/`SIGFPE`) before software saturation (`§4` line 46) can run.
  - **Probe [`attack-abi-stack`](probes/attack-abi-stack/results.txt):** Negative tie `-3.5` gives **`-4`** under exact ties-to-even vs **`-3`** under `(x + 32768) >> 16`; `§4` omits the signed lowering rule.
- **Cost to reverse:** **Costly** — alters x86-64 codegen, `PIC1` validation, and `fx` lowering.
- **Fix:** Emit 4 KiB stack probes when `frame > 4096`; lower `fx` division via unsigned 128÷64 software division + sign/ties-to-even rounding + saturation; mandate `endbr64` on `PIC1` entries.

#### D7. Hard `VK_EXT_swapchain_maintenance1` dependency, missing instance extensions, sync2 barrier hazard, and queue race
- **Breaks:** Driver 8 (Vulkan), Driver 11 (Performance), M7, Scenario 2.
- **Reproduction:**
  - **Probe [`attack-vk-budget`](probes/attack-vk-budget/results.txt):** On this PC, RTX 4070 exposes `VK_EXT_swapchain_maintenance1`, but **`GPU1: 'AMD Radeon(TM) Graphics'` (Vulkan `1.4.315`) has `EXT_swapchain_maintenance1=False` and `KHR_swapchain_maintenance1=False`**. Unconditionally requiring it (`§5` line 60) fails device creation on valid GPUs.
  - **Probe [`attack-vk-budget`](probes/attack-vk-budget/results.txt):** Using only `§8` line 107's instance extensions (`VK_KHR_surface`, `VK_KHR_win32_surface`) with `VK_EXT_swapchain_maintenance1` triggers **`[VUID-vkCreateDevice-ppEnabledExtensionNames-01387]`**: missing `VK_EXT_surface_maintenance1` (and `VK_KHR_get_surface_capabilities2`).
  - **Sync2 barrier bug (`§5` line 60):** Waiting on acquire at `COLOR_ATTACHMENT_OUTPUT` requires `srcStageMask = COLOR_ATTACHMENT_OUTPUT_BIT` on the `UNDEFINED -> COLOR_ATTACHMENT_OPTIMAL` barrier ([WSI](https://docs.vulkan.org/spec/latest/chapters/VK_KHR_surface/wsi.html)); `§5` omits `srcStageMask`.
  - **Busy-spin & queue race:** `acquire(timeout=0)` + skip (`§5` line 58) without pacing (`VulkanFramePresenter.cs:31–81`) spins 100% CPU when occluded/FIFO-full; `"exercise candidate rendering offscreen"` (`§7` line 81) on a worker thread races on `§5`'s single `VkQueue` (externally synchronized per [Vulkan Threading](https://docs.vulkan.org/spec/latest/chapters/fundamentals.html#fundamentals-threadingbehavior)).
- **Cost to reverse:** **Costly** — affects Vulkan init, WSI lifecycle, and hot-update staging.
- **Fix:** Add `VK_KHR_get_surface_capabilities2` + `VK_EXT_surface_maintenance1` to §8; make `swapchain_maintenance1` optional with `N-2` fence retirement fallback; set `srcStageMask = COLOR_ATTACHMENT_OUTPUT_BIT`; pace skipped frames; confine worker GPU prep to thread-safe `vkCreateGraphicsPipelines` (or submit offscreen on the frame thread).

#### D8. Budgets break on vendor GPU padding, window resizes, driver CPU RSS, and multi-world fragmentation
- **Breaks:** Driver 9 (Bounded memory), M3, Scenario 3.
- **Reproduction:**
  - **Probe [`attack-vk-budget`](probes/attack-vk-budget/results.txt):** On RTX 4070, a `640x360` `BGRA8_SRGB` image (`921,600 B` logical) requires **`983,040 B` (`+6.67%`, `align=1024`)**; a `16 B` UBO requires **`64 B` (`4x`)**; `bufferImageGranularity = 1024 B`; a `3840x2160` resize jumps one image to **`33,423,360 B`** (`prefersDedicated=1`, so 3 images = `95.63 MiB` vs `16 MiB` `gpuBytes`!), and `dot.paint 32000000` (`§9` line 145) has no resize cap. Meanwhile Vulkan driver init + 1 triangle pipeline raised process Private RAM **`6.85 -> 89.03 MiB`** (`WorkingSet 124.64 MiB`). Multi-world admission (`§6` line 71) also lacks slab allocation to prevent external fragmentation.
- **Cost to reverse:** **Costly** — changes `Cost`, admission checks, surface resize rules, and node pools.
- **Fix:** Cap `surface` by declared `maxExtent`, verify `vkGetImageMemoryRequirements2` + `bufferImageGranularity` against slack-priced `gpuBytes` at admission, budget fixed driver RSS separately, and chunk node arenas into fixed-size slabs.

#### D9. M1 latency traps: pull-only channel, cold `.NET` startup, `fsync` in tick `T`, and head-poisoning boot
- **Breaks:** M1 (`<= 2 s` LAN, `< 100 ms` compile), Driver 4, Driver 11, Scenarios 2 & 4.
- **Reproduction:**
  - **Probe [`attack-m1-timings`](probes/attack-m1-timings/results.txt):** Cold `dotnet` CLI startup takes **`36.80 / 37.58 / 38.85 ms`** (min/med/max), eating ~38% of `< 100 ms` if `puckc publish` (`§12` line 205) spawns cold; `512 B` `Flush(disk)` takes **`0.347 / 0.471 / 3.363 ms`**, which inside tick `T`'s synchronous commit (`§7` line 81) threatens 16.67 ms frames across 4 machines. `§12` line 205 provides only pull `GET /head/<hex I>` (no push), and if a refused `REL1` sits at channel head, fresh joiners must walk `REL1.parent` backward over multiple HTTP round trips.
- **Cost to reverse:** **Costly** — affects channel HTTP/SSE protocol, `REL1`, and `puckc` invocation.
- **Fix:** Run `puckc` as a persistent local daemon; add `GET /watch/<hex I>` (SSE/long-poll) + `/channel/<hex I>/valid`; commit hot updates off-frame for a future scheduled tick `T = now + leadTicks`.

#### D10. Hand-emitted PE32+/ELF64 probes miss §8 claims and glibc symbol versioning
- **Breaks:** Driver 8 (Native Windows/Linux boot), M6, Scenario 5.
- **Reproduction:** **Probe [`attack-pe-elf-audit`](probes/attack-pe-elf-audit/results.txt)** on `exit42.exe` / `exit42.elf`: `exit42.exe` has `DataDir[3] .pdata = 0`, `DataDir[5] .reloc = 0`, no `HIGH_ENTROPY_VA` (`DllCharacteristics=0x0140`), and writable `.idata` (`0xC0000040`). `exit42.elf` has only **2 `PT_LOAD`s** (headers/INTERP/dynsym/dynstr/hash/rela mapped `R-X`), no `PT_GNU_RELRO`, no `DF_BIND_NOW`/`DT_BIND_NOW` (contrary to `§8` line 91 `"eager GOT"`), and **no `DT_VERSYM`/`DT_VERNEED`**—unversioned `libc.so.6` imports fail or bind legacy compat symbols for `dlopen`/`pthread_create`.
- **Cost to reverse:** **Costly** — requires upgrading boot PE32+/ELF64 emitters before stub release.
- **Fix:** Emit 3 `PT_LOAD`s (`R--`/`R-X`/`RW-`), `PT_GNU_RELRO`, `DF_BIND_NOW`, and `DT_VERSYM`/`DT_VERNEED` on ELF64; emit `.rdata`, `.pdata`, `.reloc`, and `HIGH_ENTROPY_VA` on PE32+.

---

### Local

#### D11. `3/2 step` forces per-tick state-bank copies through single `Span in`
- **Breaks:** Driver 11, M7.
- **Reproduction:** `§12` line 220 passes `bank, Cut -> next bank, hash` through `Call` (`§8` line 105), which has only one `Span in`. Copying up to 8 MiB into/out of `Call` adds needless bandwidth every 60 Hz tick.
- **Cost to reverse:** **Local**.
- **Fix:** Keep state banks inside `Call.context`; pass only `Cut` in `Call.in` and `D stateHash` in `Call.out`.

#### D12. Misreads `mangohud-logger-thread-unload.md` (`vkDestroyInstance` vs `dlclose`)
- **Breaks:** Driver 8 hazard hygiene (`§7` line 87).
- **Reproduction:** `docs/upstream/mangohud-logger-thread-unload.md:10–15` crashes when the Vulkan loader unloads `libMangoHud.so` inside **`vkDestroyInstance`**, not when `libvulkan.so.1` is unloaded.
- **Cost to reverse:** **Local**.
- **Fix:** Keep the active `VkInstance` alive across Role 2 swaps via the resident registry rather than relying solely on keeping `libvulkan.so.1` resident.

#### D13. Slice `module Drift` hardcodes `surface.clear(...)`
- **Breaks:** Driver 2 (Composable modules).
- **Reproduction:** `§9` line 127 puts `write(surface.clear(0f,0f,0f,1f))` inside `Drift.paint#1`; instantiating two `Drift` modules creates conflicting/destructive clears.
- **Cost to reverse:** **Local**.
- **Fix:** Lift `surface.clear(...)` to the world/pass graph and bind `Drift.paint` to a render-target port with `load=preserve`.

#### D14. SPIR-V 1.5 `OpEntryPoint` `PushConstant` rule & shared CPU/GPU numeric vacuum
- **Breaks:** Driver 7, Driver 8 (SPIR-V).
- **Reproduction:** **Probe [`attack-vk-budget`](probes/attack-vk-budget/results.txt):** `spirv-val --target-env vulkan1.3` passed `vert.spv` (`exit=0`) and rejected `vert_no_pc_iface.spv` (`exit=1`: `"Interface variable id <4> is used by entry point 'main' id <1>, but is not listed as an interface"`). Separately, `§5` line 56 shares pure functions across CPU (`fx`) and GPU (`f32`), yet `§9` forbids implicit conversions and defines no scalar-generic polymorphism.
- **Cost to reverse:** **Local**.
- **Fix:** List all used Storage Classes (including `PushConstant`) in `OpEntryPoint`; add pure scalar-generic functions if CPU/GPU sharing is retained.

---

## 2. Scenarios Walked

1. **Player `P` inside Zone `A` -> Zone `B` (different machine), authority moves, replay equality:**
   `A` runs `3/2 step(Cut_A)` reading `P`'s `Sample` from `n-1`; synchronous coupling (`§1` line 14) stalls `A` if `P` drops a tick on Wi-Fi. At crossing `T`, `A`, `B`, `P` prepare from `T-1` (`§1` line 15)—assuming `T_A == T_B == T_P` across independently booted machines—and **`P`'s writer** owns the decision, letting a disconnected player stall both zones (**D1**); `World.links` changes are absent from `SIM1` (**D1**). When `B`'s writer moves to Machine 3, `term` increments to `term+1`, changing `SIM1` because `term` is hashed in instance zero (**D3**)—breaking replay equality against `term=1`.
2. **Hot update mid-run on 4 machines (`red` edit -> add+reorder fields -> uncarriable -> GPU in flight -> slow machine -> refusal -> live core):**
   - *Constant `red`:* `puckc` emits `frag` (`role 5`), `PLN1`, `REL1`. Workers compile pipelines (`1.47 ms` med on 4070), **but** single-`VkQueue` offscreen rendering (`§7` line 81) races with the frame thread (**D7**). One slow fetcher stalls tick `T` for all 4 machines (**D9**).
   - *Add `laps#2` + reorder two fields:* `LAY1` orders offsets by `(path, tag)`, keeping old offsets and deriving `TRN1` default-zeroing for `laps#2`, **but** missing retired-tag lineage (**D4**) leaves tag reuse/swaps unchecked.
   - *Uncarriable (`fx2 -> i16x2` without `migrate`):* `puckc` refuses (`exit 2`), or runtime `0/7 trial` refuses and `0/6 decide(0 Abort)` keeps old state executing `T` (`§7` line 83). Old pipelines retire via present fences (`VK_EXT_swapchain_maintenance1` fails on GPU1 AMD without fallback, **D7**).
   - *Live core (`Role 2`) swap:* `0/5 stage` + `0/7 trial` cannot rebind `WndProc` callbacks, cannot track/quiesce Role 2 worker threads, and has no Role 2 `LAY1`/`migrate` contract (**D2**).
3. **World loads modules up to declared memory budget, then one more:**
   `PLN1` statically sums module `Cost`s plus two generations, two state banks, `view[3]`, stacks, and scratch (`§6` line 71); adding one more `use` fails linking (`"candidate needs 9 MiB of 8 MiB CPU..."`). Runtime code has no allocator (`no malloc/VM`), returning typed `Option`/`Result` on full pools. **Breaks (D8):** `gpuBytes` uses logical sizes (missing `+6.7%` image / `4x` UBO padding and `bufferImageGranularity`), 4K resize blows `16 MiB` (`95.6 MiB` for 3 attachments), host Vulkan driver adds `+82.18 MiB` Private RAM outside `cpuBytes`, and multi-world node pools lack slab rules against fragmentation.
4. **Edit to pixels in 2 s on 4 LAN machines, compile < 100 ms:**

   | Stage | Source / Assumption | Measured / Target | Risk |
   |---|---|---|---|
   | 1. Save -> `puckc` start | `attack-m1-timings` (cold `dotnet`) | **`37.58 ms`** med (`38.85` max) | Eats 38% of `<100 ms` unless daemonized (**D9**) |
   | 2. Parse/check/emit/pack | `core.md` §10 line 158 | `~90 ms` cold target | Warm edit must hit `<50 ms` |
   | 3. RSA-3072 sign | `attack-m1-timings` | **`1.276 ms`** med | Negligible |
   | 4. Upload + notify 3 peers | `§12` line 205 (pull `/head/`) | `1–5 ms` + **poll delay** | No push endpoint (**D9**) |
   | 5. Verify + `PIC1` map | `attack-m1-timings` + `load` | `0.028–6.360 ms` + `7.57 µs` | Negligible |
   | 6. `vkCreateGraphicsPipelines` | `attack-vk-budget` (4070) | **`13.37 ms`** cold / **`1.47 ms`** med | Deck/RADV unmeasured |
   | 7. Tick `T` + `fsync` + RTT | `attack-m1-timings` (`Flush`) | `16.67 ms` + **`0.471–3.363 ms`** | eMMC/Wi-Fi hitch risk (**D9**) |
   | 8. VSync scanout | `60 Hz` | `0–16.7 ms` | Cheap once committed |

5. **Windows + Linux stubs without C++ tools & self-update:**
   C# backend emits PE32+ and ELF64 directly (`§8` line 91), though current probes lack `.pdata`/`.reloc`/`HIGH_ENTROPY_VA` on Windows and 3 `PT_LOAD`s/`PT_GNU_RELRO`/`DF_BIND_NOW`/`DT_VERSYM`/`DT_VERNEED` on Linux (**D10**). Stub RSA-3072 verification fits comfortably off-frame (`0.028 ms` .NET / `6.36 ms` pure 48-limb in `attack-m1-timings`). Self-update breaks on Windows `.exe` replacement, missing `INST1` schema, missing Gate ops, and `minGate` deadlocks (**D5**).
6. **Determinism hash (`SIM1`) on Windows and Linux:**
   - *Layout/padding/alignment:* `LAY1` + `encode(state)` omits padding (`§3`), **except** freed bounded-pool slots lack zero-on-free (**D3**).
   - *Calling convention:* Explicit `Call*` (`RCX` vs `RDI`, `§8`) + canonical `encode`, **except** missing Win64 stack probing crashes >4 KiB frames (**D6**).
   - *Floats in simulation:* Effect system bans `f32` (`§4, §9`), **except** `IDIV` traps on saturating `fx` division and negative tie-breaking is unspecified (**D6**).
   - *Iteration order:* Rule DAG sorted by `(path, ruleTag)`, `Cut` sorted by `(binding, seq)` (`§4`), **except** instance-zero collections lack sort keys (**D3**).
   - *Uninitialised bytes:* Definite assignment + zeroed sum tails (`§3`), **except** `term` in `SIM1` breaks cross-machine authority-move replay (**D3**).

---

## 3. What to Keep

- **Immutable whole-plan generation swaps (`§1, §7`)** with dual state banks and `view[3]` triple-buffering.
- **Closed `PIC1` code container (`§8`)** (`7.57 µs` median 4 KiB map/seal/call/free on Windows; zero CRT/TLS/relocs).
- **Tag-ordered canonical `SIM1` byte encoding (`§3`)** independent of host struct padding.
- **Static simulation vs presentation effect isolation (`§4, §9`)** with Q48.16 and SHA-256 RNG counters.
- **Direct C# -> x86-64 + SPIR-V (`§10`)** eliminating JSON and `dxc`.
- **Single signed `REL1` channel (`§11`)** with no local dev bypass.
- **Unified `Call*` gate struct (`§8`)** once extended with callbacks, worker threads, and stub staging.

---

## 4. Probes Run & Results

All builds ran under `puck lease build --holder vnext-attack-codex` (sandbox-local `APPDATA`/`NUGET_PACKAGES`); GPU runs ran under `puck lease gpu --holder vnext-attack-codex`.

| Probe | Key Measured Output | Artifact |
|---|---|---|
| `load` (rerun) | `exit42.exe` = `42`; 4K/64K/1M median **`7.57 / 50.38 / 577.65 µs`** (`core.md`: `6.17 / 51.67 / 566.36 µs`); `vkCreateInstance` + loader `1.4.363`. | [`Load.csproj`](probes/load/Load.csproj) |
| `attack-pe-elf-audit` | `exit42.exe`: `DllChars=0x0140`, `.pdata=0`, `.reloc=0`, `.idata` RW. `exit42.elf`: 2 `PT_LOAD`s (`R-X`+`RW-`), `RELRO=False`, `BIND_NOW=False`, `VERSYM/VERNEED=False`. | [`results.txt`](probes/attack-pe-elf-audit/results.txt) |
| `attack-abi-stack` | Unprobed 128 KiB stack exit **`0xC0000005`**; probed exit **`42`**; non-leaf+unwind **`20.58 / 21.14 / 21.94 µs`**; `IDIV` overflow **`0xE0434352`**; `-3.5` tie `-4` vs `-3`. | [`results.txt`](probes/attack-abi-stack/results.txt) |
| `attack-vk-budget` | GPU1 AMD lacks `VK_EXT_swapchain_maintenance1`; **`[VUID-vkCreateDevice-ppEnabledExtensionNames-01387]`**; Private RAM **`6.85 -> 89.03 MiB`** (`WS 124.64 MiB`); `640x360` **`983,040 B`**, 4K **`33,423,360 B`**, 16 B UBO **`64 B`**; `spirv-val` `exit=1` without `PushConstant` interface; pipeline **`13.369 ms`** cold / **`1.473 ms`** med. | [`results.txt`](probes/attack-vk-budget/results.txt) |
| `attack-m1-timings` | Cold `dotnet` CLI **`36.80 / 37.58 / 38.85 ms`**; RSA-3072 Sign **`1.276 ms`**, Verify **`0.028 ms`** (48-limb **`6.360 ms`** med / **`65.253 ms`** max); 512 B `Flush(disk)` **`0.347 / 0.471 / 3.363 ms`**. | [`results.txt`](probes/attack-m1-timings/results.txt) |

---

## 5. What Could Not Be Tested and Why

- **WSL / Linux (`exit42.elf`, `Load.dll` on Linux):** `wsl.exe` failed inside the sandbox with **`Wsl/E_ACCESSDENIED`**. On Steam Machine/Linux run `./experimental/vNext/design/probes/load/bin/Release/net10.0/exit42.elf; echo $?`, `dotnet .../Load.dll`, and `readelf -lWd exit42.elf`.
- **Steam Machine (RADV/ACO/XCB/evdev):** No Linux kernel or RADV locally; `swapchain_maintenance1`, MangoHud unload, and ACO spilling unverified.
- **Steam Deck, RTX 2060, and 4-machine M1/M8 runs:** Hardware absent locally (virtual pad, eMMC `fsync`, Wi-Fi LAN latency, WDAC/policy, and syntax comprehension test).
