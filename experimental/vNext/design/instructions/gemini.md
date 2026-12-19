# Clever uses of the machine for puckc and Puck vNext

Measured 2026-12-19 on the 4070 PC (Ryzen 7 7800X3D, Zen 4, Windows 11 26300) with clang 19.1.6 (`-std=c17 -O2 -march=x86-64-v3 -fno-builtin-memcpy -fno-builtin-memcmp -fno-builtin-memset -fno-builtin-strlen`), one program at a time, pinned to core 0 (cores 0 and 2 for two-thread tests). Background load widened some spreads; p10–p90 bounds are shown. Portable C17 sources and a Linux `Makefile` (`make run`) live in `experimental/vNext/design/instructions/measured/gemini/` for the Deck, Steam Machine, Surface, and 2060. GPU checks used `spirv-val --target-env vulkan1.3` and CPU equivalence only (no GPU run).

Eight ideas below are new (beyond the owner's list and `maths-instructions.md`): range-proved Q48.16 `vpmuldq`, minimal vector core, delta compaction + dirty-page hashing, user-mode `mwaitx`/`tpause` pacing, non-tearing 16-byte `vmovdqa` + separated SPSC ring, bit-parallel contiguous run search, Lemire `fastmod` + SWAR parsing, random-walk `prefetcht0`, LUT/AVX2 3D Morton keys, and PIR-driven SPIR-V hints.

## Ranked summary (gain × frequency)

| Rank | Idea | Home & frequency | Gain (7800X3D) | Where it lives | Steam Deck |
|---|---|---|---|---|---|
| 1 | Range-proved Q48.16 `fixed` fast path | `Emitter.cs`, every tick | mul 2.21×/6.50×, add 2.79×/6.79× | Compiler unseen | AVX2 |
| 2 | Minimal vector core (`u8x32`, `u32x8`, `u64x4` + 4 ops) | `Packed.cs`, `Xxh3`, `Bytes`, every tick | XXH3 27.2×, `Bytes` 4.6×–50.2× | Language + `std` | AVX2 |
| 3 | Branchless delta compaction & dirty-page hash | `States.hash` (60 Hz), peer sync | delta 1.82×–2.59×, hash 1.44×–1.53× | `std` / `node` | AVX2 |
| 4 | User-mode timed wait (`mwaitx` / `tpause`) | `gpu.puck:1324`, 60–144 Hz | 0.20 µs vs 14,875 µs OS wait | Node/host | `MWAITX` |
| 5 | Aligned 16 B `vmovdqa` & separated SPSC ring | `Presents`, `Devices.Ring:19`, `Frames:15` | `vmovdqa` 4.5×–22.5×; ring 1.25× | Built-in + layout | AVX2 |
| 6 | Bit-parallel run search, `popcnt`, `tzcnt`+`blsr` | `pool.puck`, entity pools | `take` 35×–44×, `in_use` 93×–121×, walk 3.8×–11.5× | `stub` + peephole | x86-64-v3 |
| 7 | Lemire `fastmod`, reciprocals, 8-digit SWAR | `Emitter.cs`, `Scheduler`, `Bytes.number` | `fastmod` 2.5×–2.9×, `t%60` 2.23×, SWAR 2.52× | Compiler + `std` | x86-64-v3 |
| 8 | Pipelined `prefetcht0` on random pool walks | Future entity/BVH pools | 1.52× (16 MiB), 1.80× (128 MiB) | Pure hint built-in | Larger win |
| 9 | 3D Morton keys without `pdep` (AVX2 / LUT) | Planned SDF octrees | 5.4× AVX2, 4.2× LUT (14× `pdep` Zen 4) | `std` (+ CPUID) | No `pdep` trap |
| 10 | SPIR-V hints + `OpBitFieldUExtract` / `OpSDot` / subgroups | `bootstrap/SpirV/`, every shader | Valid SPIR-V 1.6 (−21.5% size) | `SpirV` + built-ins | Vulkan 1.3 |

## Ten ideas

### 1. Range-proved Q48.16 `fixed` fast path (scalar 64-bit and AVX2 `vpmuldq`)
- **Home:** `bootstrap/Compiler/X64/Emitter.cs` (`FixedArith`, lines 753–815). Runs every tick.
- **Evidence:** `02_range_fixed_simd.c`, 2M random Q48.16 pairs in `[−32767.99998, +32767.99998]` + 17×17 corners, 0 mismatches. This **refutes `maths-instructions.md`**, which claimed Q48.16 cannot use `vpmuldq`. When Moore intervals prove both operands fit in signed 32-bit raw values, the product fits in signed 64 bits and never saturates. Adding `((p>>16)&1)+0x7FFF` and emulating AVX2's missing `vpsraq 16` via XOR-sign-bias (`(x^(1<<63))>>u16 - (1<<47)`) matches canonical RNE bit-for-bit.
  - Mul (2,048): 128-bit+sat **2.12 ns** [1.86, 2.27] → range64 **0.96 ns** [0.63, 1.10] (**2.21×**) → AVX2 **0.33 ns** [0.23, 0.35] (**6.50×**).
  - Add: sat+MIN **1.19 ns** [0.78, 1.27] → range64 **0.43 ns** [0.26, 0.45] (**2.79×**) → AVX2 **0.18 ns** [0.17, 0.20] (**6.79×**).
- **Machines:** All five have AVX2 (x86-64-v3); no dispatch needed.
- **Lives:** Unseen in `Emitter.cs` using PIR `prove` bounds.
- **Cost:** Low (~40 lines) for scalar 64-bit; moderate once 64-bit vectors exist.
- **Determinism:** Safe if guard excludes `INT32_MIN` (`|raw| ≤ 2^31−1`; add `|a|+|b| ≤ 2^63−1`).

### 2. Minimal language vector core (`u8x32`, `i32x8`/`u32x8`, `u64x4` + 4 ops)
- **Home:** `bootstrap/Compiler/X64/Packed.cs`, `src/std/xxh3.puck`, `src/std/bytes.puck`. Today only `vec4<u32>` stays packed; `fixed` is scalar and there are no byte or 64-bit vectors.
- **Design:** Add `u8x16`/`u8x32`, `i32x8`/`u32x8`, `u64x4`/`i64x4` with lanewise arithmetic/shifts/compares plus **four non-arithmetic ops**: `movemask`, `table_lookup` (`vpshufb`/`tbl`), `mul_low32_wide` (`vpmuldq`/`vpmuludq`), and `select`. That covers XXH3, `Bytes`, nibble tables, Q48.16/Q16.16 vectors, bit-slicing, delta compaction, and Morton dilation.
- **Evidence:** `04_delta_compact.c` (XXH3-128, 64 pages match): scalar **2,715.8 µs** [1,837, 2,927] → AVX2 **99.9 µs** [97.8, 142.2] (**27.2×**; vs ~580 µs `puckc` scalar on 2060, still ~5.8×). `06_swar_bytes.c` (50K random, 0 mismatches): 32 B `equal` **8.63→1.89 ns** (**4.6×**), `blank` **14.12→1.26 ns** (**11.2×**), `order` **8.69→1.68 ns** (**5.2×**); 4 KiB `equal` **870.7→44.0 ns** (**19.8×**), `blank` **1,735.4→34.6 ns** (**50.2×**), `order` **876.1→56.7 ns** (**15.4×**).
- **Machines:** All five have AVX2; AArch64 maps to NEON (`tbl`, `smull`).
- **Lives:** Language types + 4 built-ins, used by `std`.
- **Cost:** Medium-high (`Packed.cs`, allocator `ymm` tracking, scalarized calls).
- **Determinism:** Exact integers; specify `vpshufb` high-bit-zero behavior explicitly for NEON parity.

### 3. Branchless AVX2 tick-delta compaction and dirty-page hashing
- **Home:** `src/node/states.puck` (60 Hz `state_t`) and peer snapshot/delta sync.
- **Evidence:** `04_delta_compact.c` (64 KiB arena, round-trip verified):
  - `@1%` dirty: plain **2.79 µs** → AVX2 `vpermd` **1.08 µs** (**2.59×**) → AVX-512 *reg* `vpcompressq` **0.94 µs** (**2.98×**).
  - `@5%`: **2.53** → **1.26** (**2.01×**) → **1.09 µs** (**2.32×**).
  - `@20%`: **3.00** → **1.64** (**1.82×**) → **1.40 µs** (**2.14×**).
  - `@50%`: **4.12** → **2.03** (**2.03×**) → **1.40 µs** (**2.94×**).
  - Dirty-scan (`vpxor`/`vpor`/`vptest`) + AVX2 XXH3 over 4 MiB: all-AVX2 **99.9 µs** → `@0%` **65.4 µs** (**1.53×**), `@1%` **66.6 µs** (**1.50×**), `@5%` **69.3 µs** (**1.44×**); breaks even near 15–20% dirty (**109.5 µs** at `@20%`, **104.8 µs** at `@50%`).
- **Machines:** AVX2 `vpermd` and dirty scan run on all five. Register AVX-512 `vpcompressq` is CPUID+XGETBV-gated on Zen 4 (4070, Steam Machine).
- **Lives:** `std` / `node` (`States.hash` caches prior 4 KiB hashes).
- **Cost:** Low (512-byte shuffle table, ~60 lines).
- **Determinism:** None. Unchanged pages keep identical prior hashes; deltas reconstruct bit-identically.

### 4. User-mode timed wait (`monitorx`+`mwaitx` / `tpause`) for `Gpu.pace`
- **Home:** `src/gpu/gpu.puck:1324` (`pace`, 60–144 Hz, final `wait_slack = 1 ms`).
- **Evidence:** `07_mwaitx_pace.c` (TSC 4.200 GHz, 64 waits/target). Default Windows `WaitOnAddress(1 ms)` overshot **14,875 µs** median [11,166, 18,000], max **30,474 µs**. Ring-3 `monitorx`+`mwaitx` (`EAX=0`, `ECX=2`, TSC timeout) worked without privileges:
  - 50/200/500 µs: **0.20 µs** median over [0.00, 0.30], max 9.3–96.8 µs (6.7–10.4 wakeups/wait).
  - 1000 µs: **0.20 µs** median, p99/max **0.50 µs** (11.05 wakeups/wait), halting the core in C1. `pause` spin hit 0.00 µs median but p99 **119.2 µs**, max **381.2 µs**, burning power.
- **Machines:** `MWAITX` (`0x80000001 ECX[29]`): 4070, Steam Machine, **Steam Deck (Zen 2)**. `WAITPKG`/`tpause` (`7/0 ECX[5]`): Surface (Alder Lake). 2060 (Coffee Lake) falls back to `pause` spin.
- **Lives:** Node/host runtime primitive (never `sim`).
- **Cost:** Low (~50 lines + CPUID). Must loop on `rdtsc` because OS interrupts cause spurious wakeups.
- **Determinism:** None; pacing is presentation-only.

### 5. Non-tearing 16-byte `vmovdqa` and cache-line-separated SPSC ring
- **Home:** `src/node/presents.puck` (16 B header), `src/node/devices.puck:19` (`written` +8 and `read` +16 share cache line 0), `src/node/frames.puck:15-24` (packed shared counters).
- **Evidence:** `08_atomic16.c` (cores 0 and 2, 5M writes): split 64-bit stores/loads tore **630,832/2,023,828 reads (31.17%)**. Aligned `vmovdqa` tore **0/1,681,005**; `lock cmpxchg16b` tore **0/5,055,619**. Load throughput: uncontended **0.69 vs 3.15 ns** (**4.5×**); 2 readers (MESI Shared vs Exclusive bounce) **0.60 vs 13.56 ns** (**22.5×**); 1W+1R **1.45 vs 13.49 ns** (**9.3×**). `09_spsc_ring.c` (10M events, checksum matched): `Devices.Ring` layout **5.73 ns/ev** [5.58, 6.57] → separated lines + cached remote index (batch 32) **4.58 ns/ev** [4.29, 5.16] (**1.25×** on one CCX; higher across chiplets).
- **Machines:** Intel SDM (AVX 16 B guarantee, GCC `-m128bit-atomic`) and AMD Zen 2/4 guarantee aligned single-line 16 B `vmovdqa` atomicity. Padding works everywhere.
- **Lives:** `node` built-in (`atomic.load128`/`store128`) + struct padding in `devices.puck`/`frames.puck`.
- **Cost:** Very low (~20 lines + padding).
- **Determinism:** Node/presentation only; enforce 16-byte alignment in codegen/verifier.

### 6. Bit-parallel run search, `popcnt`, and `tzcnt`+`blsr` walk
- **Home:** `src/stub/pool.puck` (`take` lines 47–59, `in_use` lines 76–78), future entity occupancy bitmaps.
- **Evidence:** `03_pool_run.c`, 1M-bit (128 KiB) bitmap, 95% full, run at 75% (2,000 random + straddling bitmaps, 0 mismatches).
  - `Pool.take`: `want=4` **414.0→11.75 µs** (**35.2×**); `16` **573.7→16.17 µs** (**35.5×**); `64` **573.5→13.13 µs** (**43.7×**); `256` **575.4→13.07 µs** (**44.0×**). Uses AVX2 full-word skip + doubling shift-AND + `lzcnt`/`tzcnt`.
  - `Pool.in_use`: plain **240.4 µs** → `popcnt` u64×4 **2.59 µs** (**92.8×**) → AVX2 Harley-Seal `vpshufb` **1.98 µs** (**121.3×**).
  - Sparse walk (64K bits): `@5%` **19.34→1.69 µs** (**11.46×**); `@25%` **22.79→6.07 µs** (**3.75×**).
- **Machines:** `popcnt`, `tzcnt`, `lzcnt`, `blsr`, and AVX2 are all in x86-64-v3.
- **Lives:** `stub`/`std` bitmaps + unseen `w & (w-1) → blsr` peephole in `Emitter.cs`.
- **Cost:** Low (~80 lines in `pool.puck`, 5 lines for `blsr`).
- **Determinism:** Exact integer results; identical lowest-slot selection.

### 7. Lemire `fastmod`, runtime reciprocals, and 8-digit SWAR parsing
- **Home:** `Emitter.cs` (`Divide`), `presents.puck:19` (`%3`), `scheduler.puck` (`t%rate`), `bytes.puck:105` (`Bytes.number`).
- **Evidence:** `05_fastmod_div.c` (2M random + edges, 0 mismatches) and `06_swar_bytes.c` (200K strings, 0 mismatches):
  - Constant `u32 % d` via Lemire `fastmod` (`c=(2^64−1)/d+1; ((c*n)*d)>>64`): `%3` **1.61→0.56 ns** (**2.90×**), `%6` **1.31→0.52 ns** (**2.54×**), `%60` **1.33→0.52 ns** (**2.58×**), `%1000` **1.30→0.52 ns** (**2.50×**). *(Caveat: Granlund-Montgomery baseline passed `shift` dynamically in a struct; true constant GM still needs 4 dependent ops vs `fastmod`'s 2 multiplies.)*
  - Runtime `u64 t%60` (reciprocal cached in `Ring`): hw `divq` **1.91 ns** → **0.86 ns** (**2.23×**).
  - `Bytes.number` (8–19 digits, 10% invalid): plain **15.37 ns** → 8-digit SWAR **6.09 ns** (**2.52×**).
- **Machines:** Pure x86-64-v3 scalar math.
- **Lives:** Unseen `fastmod` in `Emitter.cs`; `std` for SWAR and runtime reciprocal.
- **Cost:** Very low (~30 lines each).
- **Determinism:** Exact algebra for all `u32` inputs and `d ≥ 1`.

### 8. Pipelined `prefetcht0` for random handle-to-body pool walks
- **Home:** Planned entity, physics-body, and BVH pools walking handle arrays into 64-byte structs.
- **Evidence:** `10_prefetch.c`, 1M random lookups (identical checksums):
  - 16 MiB (L3 hit on 7800X3D, **DRAM miss on Deck's 4 MiB L3**): plain **2.25 ns** [2.14, 2.44] → `K=8` **1.81 ns** (**1.24×**), `K=16` **1.75 ns** (**1.29×**), `K=32` **1.48 ns** (**1.52×**).
  - 128 MiB (DRAM miss here too): plain **5.39 ns** [3.23, 6.02] → `K=8` **4.46 ns** (**1.21×**), `K=16` **3.72 ns** (**1.45×**), `K=32` **2.99 ns** (**1.80×**).
- **Machines:** SSE `prefetcht0` on all five; AArch64 uses `prfm pldl1keep`.
- **Lives:** Pure hint built-in (`prefetch(ptr)`).
- **Cost:** Tiny (~10 lines). Never faults on bad speculative addresses on x86.
- **Determinism:** None; zero observable effect.

### 9. 3D Morton keys without `pdep` (AVX2 `vpshufb` / 1 KiB LUT)
- **Home:** Planned 3D SDF octrees, voxel chunks, and broadphase hashes.
- **Evidence:** `11_morton3d.c`, 21-bit `(x,y,z)→63-bit`, 2M random triples + corners (0 mismatches across all 5 methods): loop **14.92 ns** [9.74, 17.80]; magic shifts **5.05 ns** (**3.0×**); 1 KiB L1 LUT **3.54 ns** (**4.2×**); AVX2 nibble `vpshufb` **2.75 ns** [2.20, 3.06] (**5.4×**); `pdep` **1.07 ns** (**14.0×** on Zen 4, **microcode trap on Deck Zen 2**).
- **Machines:** AVX2 and LUT are fast everywhere; dispatch `pdep` only off Zen 2.
- **Lives:** `std` helper (single meaning, optional CPUID `pdep`).
- **Cost:** Low (~50 lines).
- **Determinism:** None; all paths produce bit-identical 63-bit keys.

### 10. SPIR-V hints from PIR proofs, `OpBitFieldUExtract`, `OpSDot`, and subgroups
- **Home:** `bootstrap/SpirV/Lower.cs` and `Emitter.cs` (every Vulkan 1.3 shader).
- **Evidence:** `13_spirv_hints.c` verified 1M random inputs for `OpSDot` (4×`i8` packed) and `OpBitFieldUExtract` vs shifts (0 mismatches). Both modules passed `spirv-val --target-env vulkan1.3` (exit 0): `plain.spv` **279 words (1,116 B)** vs `hints.spv` **219 words (876 B, −21.5%)** even after adding `NoSignedWrap` (4469), `NoUnsignedWrap` (4470), `OpLoopMerge` `Min|MaxIterations` (`0x30`), `OpBitFieldUExtract`, `OpSDot` (`SPV_KHR_integer_dot_product`), and `OpGroupNonUniformBallot` + `BitCount`.
- **Machines:** Core in Vulkan 1.1/1.3 across all five GPUs (Deck RDNA2 has native `v_dot4_i32_i8`). Driver timing pending.
- **Lives:** `SpirV` back end (hints unseen) + optional GPU built-ins.
- **Cost:** Low (~25 lines) for wrap/loop hints; moderate for dot/subgroup built-ins.
- **Determinism:** Presentation-only; never mark `.wrap` ops `nsw`/`nuw`.

## What I tried and dropped, with why

- **AVX-512 masked memory compress-store (`vpcompressq [mem]`)** (`04_delta_compact.c`): **10× slower than the register form** on Zen 4 — **11.62 µs** (`0.26×`) at `@20%` and **14.14 µs** (`0.29×`) at `@50%`, vs **1.40 µs** (`2.94×`) for register `vpcompressq` + unaligned `vmovdqu64` store. Compress in registers, store unaligned.
- **Non-temporal stores (`vmovntdq`+`sfence`) before readback** (`12_copy_nt_traps.c`): Hurts `Presents`/`Migrations` followed by `States.hash` — **3.19× slower** at 4 KiB (571 vs 179 ns), **1.92×** at 64 KiB (5,128 vs 2,671 ns), **1.38×** at 4 MiB (246 vs 179 µs).
- **`rep movsb` for small/medium copies** (`12_copy_nt_traps.c`): **2.24× slower** than AVX2 at 16 B (3.56 vs 1.59 ns), **1.33×** at 48 B, **2.68×** at 256 B (7.26 vs 2.71 ns), **1.15×** at 4 KiB; ties only at ≥64 KiB (0.97× at 1 MiB).
- **Memory-operand `bts [mem], reg`** (`03_pool_run.c`): **0.726 ns/op** vs **0.443 ns/op** register `load`/`or`/`store` (**1.64× slower**).
- **Software `prefetcht0` on sequential scans** (`10_prefetch.c`): Hardware prefetcher wins — 4 MiB **0.60 ns** plain vs **0.61 ns** T0 (`0.98×`), NTA (`0.97×`); 128 MiB **1.24 ns** plain vs **1.33 ns** T0 (`0.93×`), NTA (`0.99×`).
- **Carry-flag `bt`+`adc` RNE in full `fixed_mul`/`fixed_div`** (`01_fixed_rne.c`): Isolated div RNE gained **1.20×** (0.96→0.80 ns) and dropped two branches, but vanished inside `fixed_mul` (**1.97→1.91 ns**, `1.03×`) and `fixed_div` (**2.45→2.51 ns**, `0.98×`) behind `imul`/`divq`. Code-size cleanup only.
- **Branch-ladder `Bytes.equal`/`blank` (6–16 B) & `/100` `Bytes.decimal` table** (`06_swar_bytes.c`, `05_fastmod_div.c`): Dispatch branches made 6 B `equal` **3.4× slower** (8.62 vs 2.52 ns); specialize fixed sizes (`equal32`). A 200 B decimal table beat hw `div` (**16.19 vs 24.48 ns**, `1.51×`) but barely beat compiler magic `/10` (**16.54 ns**, `1.02×`).
