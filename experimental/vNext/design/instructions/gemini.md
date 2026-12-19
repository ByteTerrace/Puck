# Engine shapes and compiler proofs beyond the first two lists

Measured 2026-12-19 on the 4070 PC (Ryzen 7 7800X3D, Zen 4, Windows 11 26300) with clang 19.1.6 (`-std=c17 -O2 -march=x86-64-v3 -fno-builtin-memcpy -fno-builtin-memcmp -fno-builtin-memset -fno-builtin-strlen`), one program at a time, pinned to core 0 (cores 0 and 2 for two-thread tests). Both prior lists are treated as known (`vpshufb` nibble tables, `clmul`, `vpternlog`, `lea`, `bzhi`/`blsi`/`blsmsk`/`blsr`/`andn`, sparse `tzcnt`+`blsr` walks, `vpermd`/`vpcompressd` compaction + Zen 4 memory-store cliff, 8-digit SWAR, `vpcmpeqb`+`vpmovmskb` scan, `bswap(load(u64))` byte ordering); every idea below starts **beyond** them.

Portable C17 programs and a Linux `Makefile` (`make run`) live in `experimental/vNext/design/instructions/measured/gemini/` for the Steam Deck, Steam Machine, Surface, and 2060. GPU checks used `spirv-val --target-env vulkan1.3` and CPU bit-equivalence only (no GPU run).

## Ranked summary (gain × frequency)

| Rank | Idea | Home & frequency | Gain (7800X3D) | Where it lives | Steam Deck |
|---|---|---|---|---|---|
| 1 | Composer AoSoA-4 + no-alias + proved Q48.16 AVX2 | `Emitter.cs` + composer, every tick | 15.4×–17.4× tick (6.5× mul, 6.8× add) | Compiler + composer | AVX2 |
| 2 | 128 B dirty-page bitmask + cached `block_hashes` | `States.hash` (60 Hz), §9 identical | 20×–282× vs all-AVX2 (≤5% dirty) | Compiler marks + `States` | AVX2 |
| 3 | Minimal vector core (`u8x32`, `u32x8`, `u64x4` + 4 ops) | `Packed.cs`, `Xxh3`, every tick | XXH3 14.9×; enables #1, #4, #5, #6 | Language + `std` | AVX2 |
| 4 | Exact branchless `snorm16→fixed` (M9 #3 miss) | `Emitter.cs:880`, every stick read | 8.33× `fixed`, 11.91× `fixed32` | Compiler unseen | AVX2 |
| 5 | AVX2 8-wide in-register bitonic network | `gpu.puck:1286` (60–144 Hz) | 18.2× vs O(N²), 9.8× vs insertion | `std` / `gpu.puck` | AVX2 |
| 6 | Branchless 8-wide AVX2 implicit B-tree | `match` >16 arms, sorted tables | 2.79×–7.79× vs binary, 2.1×–2.6× Eytz | Compiler + `std` | AVX2 |
| 7 | User-mode timed wait (`mwaitx` / `tpause`) | `gpu.puck:1324`, 60–144 Hz | 0.20 µs vs 14,875 µs OS wait | Node/host | `MWAITX` |
| 8 | Aligned 16 B `vmovdqa` & separated SPSC ring | `Presents`, `Devices.Ring:19`, `Frames` | `vmovdqa` 4.5×–22.5×; ring 1.25× | Built-in + layout | AVX2 |
| 9 | Run search, `fastmod`, `prefetcht0`, `select64`, Morton 3D | `pool.puck`, `Emitter.cs`, pools | `take` 35–44×, `fastmod` 2.5–2.9×, `select64` 22.6× | Compiler + `std`/`stub` | No `pdep` trap |
| 10 | SPIR-V hints + `OpBitFieldUExtract` / `OpSDot` / subgroups | `bootstrap/SpirV/`, every shader | Valid SPIR-V 1.6 (−21.5% size) | `SpirV` + built-ins | Vulkan 1.3 |

## Ten ideas

### 1. Composer-owned AoSoA-4 + no-alias + range-proved Q48.16 AVX2
- **Home:** `bootstrap/Compiler/X64/Emitter.cs` (`FixedArith`, lines 753–815) and the composer's arena layout. Runs every tick across entity/physics arrays.
- **Evidence:** `14_noalias_aosoa.c` runs the exact `slice.puck` tick (`drag`, `accel`, `unit`, `clamp`) over 64-byte bodies (only `px,py,vx,vy` hot), verified bit-exact for 16 ticks (0 mismatches). `02_range_fixed_simd.c` also verified 2M random pairs in `[−32767.99998, +32767.99998]` + 17×17 corners (0 mismatches), **refuting `maths-instructions.md`**, which claimed Q48.16 cannot use AVX2 `vpmuldq`: Moore ranges proving `|raw| ≤ 2^31−1` guarantee the product fits in signed 64 bits with no saturation, and XOR-sign-bias (`(x^(1<<63))>>u16 - (1<<47)`) matches canonical RNE without `vpsraq`.
  - `N=256` (L1): AoS no-alias off 128-bit **18.74 ns/body** [14.16, 22.96] → no-alias+range64 **2.65 ns** (**7.08×**) → AoSoA-4+AVX2 **1.22 ns** [0.88, 1.54] (**15.38×**, 2.17× over range64).
  - `N=16,384` (1 MiB AoS / 512 KiB hot AoSoA): **16.02** → **2.00** (**8.00×**) → **0.92 ns** [0.88, 1.29] (**17.37×**).
  - Isolated Q48.16 (`02`): mul **2.12→0.96** (2.21×)→**0.33 ns** (6.50×); add **1.19→0.43** (2.79×)→**0.18 ns** (6.79×).
- **Machines:** All five have AVX2 (x86-64-v3); zero dispatch.
- **Lives:** Unseen in `Emitter.cs` + composer splitting hot tick fields from cold fields.
- **Cost:** Low for scalar no-alias/range64 (~40 lines); medium for AoSoA-4 arena packing.
- **Determinism:** Exact if range guard excludes `INT32_MIN` (`|raw| ≤ 2^31−1`; add `|a|+|b| ≤ 2^63−1`).

### 2. 16-word dirty-page bitmask + cached `block_hashes` for `States.hash`
- **Home:** `src/node/states.puck` (60 Hz). Computes the exact `spec/layout.md` §9 `state_t` digest without changing the spec.
- **Evidence:** `15_dirty_state_hash.c`, 4 MiB arena (1,024 × 4 KiB pages), bit-exact 16 B `state_t` verified at every dirty count (0 mismatches). The compiler marks one bit in a 128-byte dirty mask on each arena write; `States.hash` walks set bits with `tzcnt`+`blsr`, re-hashes only dirty pages into a cached 16 KiB `block_hashes` array, and hashes the 16 KiB table (cost includes marking dirty bits):
  - All-scalar XXH3: **1,432.2 µs/tick** [1,418.5, 1,482.1]; all-AVX2: **96.0 µs** (**14.9×**).
  - `1/1024 (0.1%)`: **0.34 µs** [0.32, 0.49] (**281.8×** vs all-AVX2, **222.3×** vs 75.7 µs diff-scan).
  - `5/1024 (0.5%)`: **1.03 µs** (**93.6×**); `10/1024 (1%)`: **1.08 µs** (**88.5×**); `51/1024 (5%)`: **4.71 µs** (**20.4×**); `205/1024 (20%)`: **21.62 µs** (**4.4×**); `512/1024 (50%)`: **62.24 µs** (**1.5×**); `1024/1024 (100%)`: **98.53 µs** (**1.0×** — negligible overhead even fully dirty).
- **Machines:** All five (AVX2 + BMI1 + `tzcnt`).
- **Lives:** Compiler emits `dirty[off>>18] |= 1ULL<<((off>>12)&63)` on `sim` arena stores; `States.hash` owns the 16 KiB cache.
- **Cost:** Low (~20 lines in codegen, ~40 in `states.puck`).
- **Determinism:** Zero risk; unchanged pages keep their identical prior XXH3-128 block hash.

### 3. Minimal language vector core (`u8x32`, `i32x8`/`u32x8`, `u64x4` + 4 ops)
- **Home:** `bootstrap/Compiler/X64/Packed.cs`, `src/std/xxh3.puck`. Today only `vec4<u32>` stays in an `xmm` register.
- **Design:** Add `u8x16`/`u8x32`, `i32x8`/`u32x8`, `u64x4`/`i64x4` with lanewise ops plus **four non-arithmetic built-ins**: `movemask`, `table_lookup` (`vpshufb`/`tbl`), `mul_low32_wide` (`vpmuldq`/`vpmuludq`), and `select`. That single core unlocks #1, #2, #4, #5, #6, and `Bytes`.
- **Evidence:** `15_dirty_state_hash.c` XXH3-128 over 4 MiB: scalar **1,432.2 µs** → AVX2 **96.0 µs** (**14.9×**; `puckc` scalar is ~580 µs on 2060, still ~6× slower). `06_swar_bytes.c` 4 KiB `equal` **870.7→44.0 ns** (**19.8×**), `blank` **1,735.4→34.6 ns** (**50.2×**).
- **Machines:** All five have AVX2; AArch64 maps to NEON (`tbl`, `smull`).
- **Lives:** Language types + 4 built-ins, used by `std`.
- **Cost:** Medium-high (`Packed.cs`, `ymm` allocator tracking, scalarized calls).
- **Determinism:** Exact integers; define `vpshufb` high-bit-zero rule explicitly for NEON parity.

### 4. Exact branchless `snorm16 → fixed` (fixing M9's #3 worst miss)
- **Home:** `bootstrap/Compiler/X64/Emitter.cs:880-893`. Runs on every stick read and controller input batch.
- **Evidence:** `17_fast_isqrt_snorm.c` Part B, **exhaustively verified on all 65,536 `int16_t` values** (0 mismatches). Replaces `Magnitude()` + clamp + sign restore with one sign-bias identity: `x = max(v, -32767); 2*x + ((x + (x>>31) + 8192) >> 14)` (dropping `max` when `INP14`/`LAY10` proves `v ≥ −32767`).
  - `Emitter.cs` scalar: **0.766 ns/el** [0.762, 0.811] → branchless scalar **0.694 ns** (**1.10×**) → **AVX2 8-wide `fixed` (i64) 0.0919 ns** [0.091, 0.094] (**8.33×**, beating clang's M9 0.432 ns by **4.7×**) → **AVX2 16-wide `fixed32` 0.0643 ns** (**11.91×**).
- **Machines:** All five (AVX2).
- **Lives:** Unseen in `Emitter.cs` (both scalar and packed lowering).
- **Cost:** Tiny (~10 lines scalar, ~15 packed).
- **Determinism:** Exhaustively proved identical for every `int16_t` value.

### 5. AVX2 8-wide in-register bitonic sorting network for `Gpu.median_cost`
- **Home:** `src/gpu/gpu.puck:1286-1311` (60–144 Hz frame pacing), plus card hands, leaderboards, and top-K queries. Currently runs a 4,096-comparison `O(N²)` nested loop over 64 durations.
- **Evidence:** `16_median_sortnet.c`, 10,000 random 64-`u32` windows (sorted, reversed, constant, heavy ties; 0 mismatches). Eight `ymm` registers run column bitonic sort, 8×8 transpose, and Batcher merges (zero branches, also gives p10/p90/min/max):
  - `gpu.puck` `O(N²)`: **662.11 ns/win** [646.9, 688.3].
  - Scalar insertion sort: **355.86 ns/win** [288.7, 401.6].
  - AVX2 bitonic network: **36.43 ns/win** [35.74, 36.82] (**18.2×** vs `O(N²)`, **9.8×** vs insertion).
- **Machines:** All five (AVX2).
- **Lives:** `std` sorting helper (`sort64_u32`), called by `gpu.puck`.
- **Cost:** Low (~70 lines once `u32x8` exists).
- **Determinism:** Exact total order; no floating point.

### 6. Branchless 8-wide AVX2 implicit B-tree for `match` and sorted tables
- **Home:** `puckc`'s `match` lowering past 16 arms (`bootstrap/Compiler/README.md`), plus glyph, entity-ID, and rule tables.
- **Evidence:** `18_simd_btree_select.c` Part A, lower-bound `u32` search, 100K queries verified per `N` (0 mismatches). Each 32 B node holds 8 sorted keys (`^ 0x80000000` for unsigned `vpcmpgtd` + `vmovmskps` + `popcnt`, zero branches):
  - `N=64` (2 levels, 288 B): branchy **5.62** | `cmov` **7.36** | Eytzinger **4.23** | **AVX2 B-tree 2.02 ns/q** (**2.79×** / **3.65×** / **2.10×**).
  - `N=512` (3 levels, 2.3 KiB): **9.66** | **17.23** | **6.09** | **2.40 ns/q** (**4.03×** / **7.19×** / **2.54×**).
  - `N=4,096` (4 levels, 18.7 KiB): **26.37** | **30.86** | **8.73** | **3.38 ns/q** (**7.79×** / **9.12×** / **2.58×**).
- **Machines:** All five (AVX2 + `popcnt`).
- **Lives:** Compiler `match` table emitter (>16 arms) and `std` static sorted-map helper.
- **Cost:** Low (~50 lines).
- **Determinism:** Exact lower-bound index.

### 7. User-mode timed wait (`monitorx`+`mwaitx` / `tpause`) for `Gpu.pace`
- **Home:** `src/gpu/gpu.puck:1324` (`pace`, 60–144 Hz, final `wait_slack = 1 ms`).
- **Evidence:** `07_mwaitx_pace.c` (TSC 4.200 GHz, 64 waits/target). Default Windows `WaitOnAddress(1 ms)` overshot **14,875 µs** median [11,166, 18,000], max **30,474 µs**. Ring-3 `monitorx`+`mwaitx` (`EAX=0`, `ECX=2`, TSC timeout) worked unprivileged: 50/200/500/1000 µs all hit **0.20 µs** median over [0.00, 0.30] (1000 µs p99/max **0.50 µs**, 11.05 wakeups/wait) while halting the core in C1. `pause` spin hit 0.00 µs median but p99 **119.2 µs**, max **381.2 µs**, burning power.
- **Machines:** `MWAITX`: 4070, Steam Machine, **Steam Deck (Zen 2)**. `WAITPKG`/`tpause`: Surface (Alder Lake). 2060 falls back to `pause` spin.
- **Lives:** Node/host primitive (never `sim`).
- **Cost:** Low (~50 lines + CPUID); must loop on `rdtsc` across OS interrupt wakeups.
- **Determinism:** None; presentation-only pacing.

### 8. Non-tearing 16-byte `vmovdqa` and cache-line-separated SPSC ring
- **Home:** `src/node/presents.puck` (16 B header), `src/node/devices.puck:19` (`written` +8 and `read` +16 share cache line 0), `src/node/frames.puck:15-24` (packed shared counters).
- **Evidence:** `08_atomic16.c` (cores 0 and 2, 5M writes): split 64-bit stores/loads tore **630,832/2,023,828 reads (31.17%)**; aligned `vmovdqa` tore **0/1,681,005**; `lock cmpxchg16b` tore **0/5,055,619**. Loads: uncontended **0.69 vs 3.15 ns** (**4.5×**); 2 readers (Shared vs Exclusive bounce) **0.60 vs 13.56 ns** (**22.5×**); 1W+1R **1.45 vs 13.49 ns** (**9.3×**). `09_spsc_ring.c` (10M events, verified): shared line **5.73** [5.58, 6.57] → separated lines + cached remote index (batch 32) **4.58 ns/ev** [4.29, 5.16] (**1.25×** on one CCX; higher cross-chiplet).
- **Machines:** Intel SDM (AVX 16 B guarantee, GCC `-m128bit-atomic`) and AMD Zen 2/4 guarantee aligned single-line 16 B `vmovdqa` atomicity. Padding works everywhere.
- **Lives:** `node` built-in (`atomic.load128`/`store128`) + struct padding.
- **Cost:** Very low (~20 lines + padding).
- **Determinism:** Node/presentation only; enforce 16 B alignment.

### 9. Pool & integer shapes: `Pool.take`, Lemire `fastmod`, `prefetcht0`, `select64`, 3D Morton
- **Home:** `src/stub/pool.puck:47-78`, `Emitter.cs` (`Divide`), `presents.puck:19`, `scheduler.puck`, future entity/card/SDF octree pools.
- **Evidence** (all verified 0 mismatches):
  - `03_pool_run.c` (1M-bit pool, 95% full, run at 75%): AVX2 skip + doubling shift-AND `Pool.take` `want=4..256`: **414–575 → 11.8–16.2 µs** (**35.2×–44.0×**); `in_use` **240.4 → 2.59 µs** `popcnt` (**92.8×**) → **1.98 µs** AVX2 (**121.3×**).
  - `05_fastmod_div.c` (2M random): Lemire `fastmod` `u32 % {3,6,60,1000}` **1.30–1.61 → 0.52–0.56 ns** (**2.50×–2.90×**; note GM baseline passed dynamic `shift`, though constant GM still takes 4 ops vs 2 multiplies); runtime `u64 t%60` reciprocal **1.91 → 0.86 ns** (**2.23×**).
  - `10_prefetch.c` (1M random 64 B handle lookups): 16 MiB (DRAM on Deck!) **2.25 → 1.48 ns** K=32 (**1.52×**); 128 MiB **5.39 → 2.99 ns** (**1.80×**).
  - `18_simd_btree_select.c` Part B (`select64(mask,k)`, 2M random, for 52-card decks/bitsets): bit loop **73.78** → `blsr` loop **3.47** → Vigna broadword SWAR **3.27 ns** (**22.6×**, branch-free) → `pdep` **0.37 ns** (Zen 4 only; microcode trap on Zen 2).
  - `11_morton3d.c` (2M random): loop **14.92** → magic **5.05** → 1 KiB LUT **3.54** (**4.2×**) → AVX2 `vpshufb` **2.75 ns** (**5.4×**) → `pdep` **1.07 ns** (Zen 4 only).
- **Machines:** All fast on x86-64-v3; gate `pdep` off Zen 2.
- **Lives:** Unseen `fastmod` in `Emitter.cs`; pure `prefetch(ptr)` hint; `std`/`stub` for the rest.
- **Cost:** Low each (~10–80 lines).
- **Determinism:** Exact integer math; `prefetch` has no observable effect.

### 10. SPIR-V hints from PIR proofs, `OpBitFieldUExtract`, `OpSDot`, and subgroups
- **Home:** `bootstrap/SpirV/Lower.cs` and `Emitter.cs` (every Vulkan 1.3 shader).
- **Evidence:** `13_spirv_hints.c` verified 1M random inputs for `OpSDot` (4×`i8`) and `OpBitFieldUExtract` (0 mismatches). Both modules passed `spirv-val --target-env vulkan1.3` (exit 0): `plain.spv` **279 words (1,116 B)** vs `hints.spv` **219 words (876 B, −21.5%)** even adding `NoSignedWrap` (4469), `NoUnsignedWrap` (4470), `OpLoopMerge` `Min|MaxIterations` (`0x30`), `OpBitFieldUExtract`, `OpSDot` (`SPV_KHR_integer_dot_product`), and `OpGroupNonUniformBallot` + `BitCount`.
- **Machines:** Vulkan 1.1/1.3 core on all five GPUs (Deck RDNA2 has native `v_dot4_i32_i8`). GPU runtime timing pending.
- **Lives:** `SpirV` back end (hints unseen) + optional GPU built-ins.
- **Cost:** Low (~25 lines) for wrap/loop hints; moderate for dot/subgroup built-ins.
- **Determinism:** Presentation-only; never mark `.wrap` ops `nsw`/`nuw`.

## What I tried and dropped, with why

- **Division-free `isqrt(u64)` via `lzcnt` + LUT + multiply-only Newton** (`17_fast_isqrt_snorm.c` A, 2M random, 0 mismatches): **17.56 ns** [16.65, 20.29] vs **8.14 ns** [7.80, 9.67] for `lzcnt` + `divq` Newton (**2.16× slower**; bit loop 22.98 ns). Keep `lzcnt` + `divq` Newton (**2.82×** over bit loop).
- **Branchless `cmov` binary search** (`18_simd_btree_select.c` A): Slower than branchy binary search at every size (**7.36 vs 5.62 ns** at 64; **17.23 vs 9.66** at 512; **30.86 vs 26.37** at 4,096). Serial `cmov` chains lose to speculation; use AVX2 B-tree or Eytzinger.
- **Non-temporal stores (`vmovntdq`+`sfence`) before readback** (`12_copy_nt_traps.c`): **3.19× slower** at 4 KiB (571 vs 179 ns), **1.92×** at 64 KiB, **1.38×** at 4 MiB.
- **`rep movsb` for small/medium copies** (`12_copy_nt_traps.c`): **2.24× slower** than AVX2 at 16 B, **2.68×** at 256 B, **1.15×** at 4 KiB; ties only at ≥64 KiB (0.97× at 1 MiB).
- **Memory-operand `bts [mem], reg`** (`03_pool_run.c`): **0.726 vs 0.443 ns/op** register `load`/`or`/`store` (**1.64× slower**).
- **Software `prefetcht0` on sequential scans** (`10_prefetch.c`): 4 MiB **0.60 ns** plain vs **0.61 ns** T0 (`0.98×`), NTA (`0.97×`); 128 MiB **1.24** vs **1.33** (`0.93×`), NTA (`0.99×`).
- **Carry-flag `bt`+`adc` RNE in full `fixed_mul`/`fixed_div`** (`01_fixed_rne.c`): Isolated div RNE won **1.20×** (0.96→0.80 ns), but vanished inside `fixed_mul` (`1.03×`) and `fixed_div` (`0.98×`) behind `imul`/`divq`.
- **Branch-ladder `Bytes.equal` (6–16 B) & `/100` `Bytes.decimal` table** (`06_swar_bytes.c`, `05_fastmod_div.c`): 6 B `equal` **3.4× slower** (8.62 vs 2.52 ns); specialize fixed sizes (`equal32`). The 200 B `/100` table beat hw `div` (**16.19 vs 24.48 ns**, 1.51×) but barely beat magic `/10` (**16.54 ns**, 1.02×). *(Also `04_delta_compact.c` independently confirmed `pack.c`'s Zen 4 compress-store cliff: `vpcompressq [mem]` **14.14 µs** vs register `vpcompressq` **1.40 µs**, **10× slower**.)*
