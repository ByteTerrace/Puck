# Review of Codex's report and combined top ten

Re-ran `vnext-ideas-codex` (`bench.c` + 7 modules) unchanged with Clang 19.1.6 (`-std=c17 -O2 -march=x86-64-v3 -Wall -Wextra`, zero warnings, CPU 15, system busy 24.5%, 0.305 s). All checks passed and Codex's ratios held (`pages` 4.60x/2.27x/0.83x, `drag` 5.01x, `division long` 2.66x, `slice proved` 1.88x, `push` 2.73x, `pool` 71.39x/10.07x/0.68x, `delta` 1.36x/1.15x, `stream` 3.88x/0.93x). Then ran `verify_codex_doubts.c` (same paired harness, CPU 15, 31 alternating pairs) on four doubts.

## Idea-by-idea critique

**1. Frozen-stripe XXH3 (`pages.c`).** Valid against the real 4,096 B vector; both sides use identical AVX2 math. The 64/64 loss (63.82->76.27 ns, 0.83x) and 104.10 ns setup cost are honestly reported. The miss is scope: assuming all 64 pages change ignores a dirty-page bitmask. On a 1,024-page (4 MiB) arena with 2/64 live stripes:
- 10 dirty pages: `all_full` 73.15 us, Codex `all_partial` 17.00 us (4.49x), dirty+`full` 0.70 us (**22.96x** vs `all_partial`).
- 64 dirty pages: `all_partial` 28.30 us (noisy; 17.05 us prior pair), dirty+`full` 6.90 us (**4.07x** vs `all_partial`).
- **Composing both wins:** dirty+`partial` drops 0.71->0.16 us (**4.56x**) at 10 dirty, 7.88->1.78 us (**4.44x**) at 64 dirty, and 6.86->3.51 us (**1.95x**) at 16/64 live stripes.

Determinism hazard matches Codex: an omitted write yields a stale hash, so masks must come from compiler-checked extents (264 B/page).

**2. `FixedDivide` branchless RNE (`arithmetic.c`).** Real win, and it **refuted my own test**. My `01_fixed_rne.c` tiled 2,048 pairs, letting branch prediction hide mispredicts (1.50->1.60 ns, 0.94x). On 65,536 distinct pairs, Codex's `2*r+(q&1); cmp; adc` beat the two-branch control 4.39->1.61 ns (**2.73x**); my `bt+adc` tied it (1.59 vs 1.59 ns, **1.00x**). The 65,536 divides/s figure fits heavy contact solving; the slice has zero divisions. Exact u64 math (`d<=2^63-1`), safe for determinism.

**3. Full-width `scale()` (`arithmetic.c`).** I suspected `times()` inflated the baseline with an unreachable `limit()`. Removing `limit()` changed nothing (1.226 vs 1.226 ns, **1.00x**). Codex's 2-mul H/L AVX2 genuinely wins **5.21x** (1.228->0.236 ns) over the **full Q48.16 range** `|x|<=2^63-1` (`0<=k<=65536`). When Moore ranges prove `|x|<2^31`, my 1-mul `vpmuldq` (AVX2 sign-bias shift) drops further to **0.165 ns** (7.43x scalar, **1.43x** faster than `scale()`). Safe; no saturation or float.

**4. PCG32 8-wide leapfrog (`stream.c`).** Matches the vector and length 0..2048 states; 3.88x at 2,048 draws, honestly 0.93x at 8. Three caveats: `batch()` recomputes the 8-step scalar `start[8]` setup every call (hoist per stream); `VPSLLVD` with count 32 exploits x86 returning 0, whereas PIR `shl` by 32 is illegal (needs a defined vector-rotate or masked shift for NEON/portability); and `NOD02` excludes stream fields today, so current frequency is zero.

**5. Common-width ZigZag delta (`delta.c`).** Valid 1.36x (145.3->107.2 ns) on dense `w=2` moving pages (1,056 B/4 KiB). Our probe found three defects:
- **Zero-width regression:** on 5%-sparse pages (464 B wire), original `stripes()` still runs `vpshufb` and 8 overlapping 16 B stores per zero-width group, **losing to scalar** (107.4 vs 94.9 ns, **0.88x**). Adding `if (w)` hits **81.1 ns** (1.17x scalar, 1.27x original) and keeps dense `w=2` at **1.28x** (160.2->123.4 ns).
- **16 B overhang:** on an all-zero page (32 B wire), original `stripes()` wrote **16 B past the wire end**; it requires private `cap+16` scratch, never a direct packet buffer.
- **Outlier bloat:** one random 64-bit delta per 16-word group inflates wire size to **4,128 B (+0.78% over raw 4 KiB)**, though `stripes()` stays 3.02x faster than scalar (326.4->107.2 ns). Caller must fall back to raw pages.

**6. Prepared push template (`frame.c`).** Verified against `slice.hex`/`slice-color.hex`, all 65,537 alphas, all flag states; 2.73x (8.25->3.03 ns/pass). Timing omits pipeline bind/swapchain context and saves ~0.46 us/s at 90 Hz. `prepare()` recognizes only one exact shape (one interpolated `fixed` pair + constants); a tiny op list generalizes better for ~132 B/pass. Floats stay in presentation.

**7. Cross-tick range proof (`motion.c`).** We independently found the same `small_axis` formula (`2*v+((v+8192+(v>>31))>>14)`). Codex fairly separated its share (`slice axis/tick`: 5.99->5.31 ns, 1.13x), leaving 1.66x (9.90->5.99 ns) for narrow temporaries. Full cross-tick closure proof across every writer plus wide/narrow dispatch on restore/migrate is a large compiler change for 0.28 us/s in the slice; ship `small_axis` alone first.

**8. Run search (`pool.c`).** Same Go shift-AND as my `03_pool_run.c`, verified exhaustively on 16-bit maps plus 20,000 cases. Tests 4,096 pages, not `pool.puck`'s 1,048,576 max, and excludes locking/commits. Honestly reports empty 1-page regression (1.29->1.90 ns, 0.68x); add a `want==1` fast path. Keep off generational sim pools.

*Dropped:* skipping `bt+adc` on `FixedMultiply` (rerun: 1.08x [1.06, 1.10]) matches my 1.03x.

## Where Codex is better than me

- **Methodology:** paired alternating trials, `[p10,p90]` bands, system-busy reporting, real `spec/vectors/` fixtures.
- **Trace-length reversal:** 65,536 distinct pairs exposed a 2.73x `FixedDivide` win my 2,048-pair loop missed.
- **Full-range SIMD scaling:** `scale()` covers all `|x|<=2^63-1` without narrow Moore ranges.
- **Honest negative controls:** `page 64/64` (0.83x), `run empty` (0.68x), `stream 8` (0.93x), `slice guard` (0.91x).
- **Tighter scope:** zero dispatch, all x86-64-v3, half my code footprint.

## Best of both — ten ideas in build order

1. **Branchless `FixedDivide` RNE** (Codex #2) — *Needs:* none (~5 lines `Emitter.cs`). `2*r+(q&1)` ties `bt+adc` (1.00x); 2.73x distinct pairs.
2. **Exact `snorm16->fixed`** (both) — *Needs:* none scalar, #7 packed. Same formula; 1.10x-1.13x scalar, 8.33x-11.91x packed.
3. **Aligned 16 B `vmovdqa` + separated SPSC ring** (Gemini #8) — *Needs:* alignment check. Kills 31.17% tearing; 4.5x-22.5x loads, 1.25x ring.
4. **Go shift-AND `Pool.take` + `want==1` path** (both) — *Needs:* none. 35x-71x fragmented/full; fixes Codex's 0.68x empty loss.
5. **128 B dirty mask + frozen-stripe `plan`** (hybrid) — *Needs:* write-mark; #7 for speed. Dirty mask beats always-on `partial` 4.07x-22.96x; composing adds 1.95x-4.56x.
6. **User-mode `mwaitx`/`tpause` in `Gpu.pace`** (Gemini #7) — *Needs:* CPUID guard. 0.20 us vs 14,875 us OS wait; `pause` fallback on 2060.
7. **Wider vector core (`u8x32`/`u32x8`/`u64x4` + 4 ops + rotate)** (Gemini #3 + Codex #4) — *Needs:* `Packed.cs`, `ymm` alloc. Unlocks XXH3 (14.9x) and #8-#10; define shift-32/rotate.
8. **Q48.16 SIMD (`scale_hl`, 1-mul if `|x|<2^31`) + AoSoA-4** (both) — *Needs:* #7 + Moore ranges. `scale_hl` 5.21x full, 1-mul 7.43x narrow, tick 15.4x-17.4x.
9. **AVX2 bitonic `sort64_u32` + implicit B-tree `match`** (Gemini #5, #6) — *Needs:* #7. 18.2x vs `O(N^2)` median; 2.79x-7.79x vs binary search.
10. **Common-width ZigZag delta + `if (w)` guard** (Codex #5) — *Needs:* #7 + `cap+16` scratch. Fixes 0.88x sparse loss (now 1.17x); dense 1.28x-1.36x; raw fallback required.

Deferred outside top ten: `frame.c` push template (generalize to op list), `stream.c` PCG32 (awaits `NOD02` streams), `SpirV` hints (awaits GPU timing).
