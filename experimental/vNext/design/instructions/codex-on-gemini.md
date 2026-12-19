# What survives a second measurement?

**Build wider integer vectors first.** Gemini has the better design for batched motion and the better first cache for a large, mostly idle world. I found three disagreements with the engine that its checks missed.

I compared `gemini.md` and `measured/gemini/` at `35f21a5d` with `codex.md` at `288457bc`. Parentheses identify programs. I reran private copies on the Windows 4070 PC, Ryzen 7800X3D, logical CPU 15, Clang 19.1.6 and Gemini's flags unless stated. Medians [p10–p90], whole-host busy per run. Compare within runs. Deck speed remains open.

## Gemini's ten claims

**1 · Motion (02, 14).** Slice has one 32-byte body. Probe 14 adds 32 cold bytes per body, broadcasts one preconverted stick, hoists forces, starts packed and checks only the final fields after 16 ticks. I corrected full deflection from −65534 to −65536 raw, allowed vectorization and replaced the control's magnitude branches with signed 128-bit round-to-even bias. For 256 bodies I got 9.43 [9.19–15.11], proved scalar 1.94 [1.91–2.53], tiled 0.90 [0.89–1.39] ns/body (85% busy). **2.2× over proved scalar** holds. Calling 15× a tick gain mixes four changes.

Adding only `restrict` to that control in a separate run gave 14.37 [9.36–15.27] → 9.07 [7.09–10.69] ns/body (96% busy). Prove disjoint spans. An effect alone gives no such guarantee.

Gemini's single signed widening multiply is simpler than my split product when both raw operands fit i32. The result can reach 2⁴⁶. Prove each subsequent range separately. Probe 02's random check covers multiply only. Transposing persistent fields changes strides, checkpoint bytes and hashes (`layout.md` §§2–9). Time scratch packing or version and migrate the layout.

**2 · Dirty pages (04, 15).** Both scalar and AVX2 on `spec/vectors/xxh3-128/values.txt` length 4096 gave `ab5bc89011beb261d66e0cd07dd194e0`. They take stripe 63 twice. Skipping it at key offset 120 and keeping 121 restored `b9cfaea2ca5626a4e91206429d1f48f9` in 15. Its root still consumes native low-first words and omits the 90-byte prefix including tick. Follow `states.puck:6` and §9's high-first big-endian digests.

15 marks each preselected page once, repeatedly using the same list. Store discovery and mutations are outside timing. Mark every crossed page including `Plans.previous` and `Inputs.apply/neutral` in `scheduler.puck:654`. Rebuild on restore or switch. Slice writes its only page every tick, where my frozen stripes help instead.

**3 · Vectors (06, 15).** Disabling builtin memcpy penalizes every scalar eight-byte load. With the stripe fix, builtins restored and automatic vectorization off, 4 MiB took 218 [215–223] versus 76 [72–82] µs (92% busy), 2.9× against scalar. One dirty page still took only 0.46 [0.39–0.53] µs before correcting the root. Probe 06 times equal or zero 4 KiB buffers. Test early misses and common 6/32-byte inputs separately.

**4 · Sticks (17).** Same signed bias as mine. Gemini tested both packed outputs exhaustively. With loop restrictions removed and test outputs aligned, Clang's magnitude loop took 0.212 [0.203–0.315] versus explicit AVX2 0.095 [0.094–0.158] ns/axis (84% busy). That's 2,048 contiguous axes. Slice reads two from six bytes. Our scalar gains agree roughly (1.10× isolated, 1.13× in my narrow tick). Keep the −32768 clamp without a source proof.

**5 · Median (16).** I fed forty ones then 24 twos. The pacer algorithm returned 2, the sort 1. Ties were checked against insertion sort. For 0–64 u64 samples, `gpu.puck:1286,1390` picks the first value whose count of strictly smaller samples comes closest to half. The probe repeats 64 already gathered u32s. Fixed pacing normally refreshes every sixteenth present, about 3.5 µs/s potential at 90 Hz.

**6 · Lookup (18).** Warm prebuilt powers of eight, unsigned lower bound, early exit on child eight. `Checker.Statements.cs:445` also needs equality, miss handling and arm dispatch. Include padding, enum width and signedness. The scheduler's refusal messages are cold. Save for large static maps.

**7 · Wait (07).** Repeating 64 one-millisecond Windows waits with `win/os.puck:454` timer settings cut overshoot from 14,377 [13,625–15,336] to 53 [1–1,000] µs (74% busy). `gpu.puck:1324` deliberately returns inside the last millisecond. Waiting there changes pacing. Measure frame deadlines and power before choosing MWAITX. Check availability per host.

**8 · Publication (08, 09, inspection only).** Zero tears cannot establish ordering. PIR §3.4 guarantees aligned plain accesses through eight bytes. `Presents.open` exchanges u64 before checking pins. A vector load cannot replace that exchange. Volatile flags race in C. Every ring event contributes the same 0x5A5A checksum, hiding duplicates. Padding, caching and batching change together under saturation. The probe spins when full. Both OS writers return false and hardcode offsets 8/16/64. Delaying read publication by 31 events can increase drops.

**9 · Pool and integers.** In 03, words `[0, UINT64_MAX]`, want 64, returned −1 versus plain 0. Check a whole free word immediately. Its 35–44× on a million pages and my 10× after a full prefix on 4,096 pages both exclude locking, marking and commit. Mapping is occasional. Popcount serves refusals.

In 05, forced division hides Clang's literal optimization. Summing 4,096 u32 remainders modulo 60 took 0.152 [0.152–0.153] versus fastmod 0.402 [0.399–0.407] ns/item (38% busy). Runtime reciprocal setup is excluded. Handle divisor one in `kept` before shifting by shift−1.

18's broadword select barely beats clearing bits (3.27 versus 3.47 ns). Require valid rank. 10 needs 32 independent handles ahead. 11 needs three bounded 21-bit coordinates. Neither has a demonstrated hot caller. Benchmark PDEP separately on Deck.

**10 · SPIR-V (13).** Both passed Vulkan 1.3 validation. Neither stores anything. `spirv-opt -O` eliminated the plain loop. Only the other adds ballot count. CPU formulas and smaller modules establish no shader gain. Require equal observable outputs, dot feature enablement (`gpu.puck:524`), subgroup stage checks and proved loop and overflow facts. A PIR `bound` alone gives no minimum trip count.

## Joint build order

1. Address the 128-bit limit in language §4 and PIR's two to four lanes. Give `Packed.cs` 32 bytes, eight i32/u32 or four i64/u64 per vector. Add widening products, mask extraction, select, shifts, i16 extension and cross-lane shuffles. Define byte lookup within each 16-byte half (low nibble indexes, high bit zeroes), lane order, safe tails, ABI and spills. Never widen shared accesses silently.
2. Vectorize XXH3 against published vectors, then bytes against mixed lengths.
3. Cache canonical pages after proving writer coverage. Add frozen stripe sums for persistently sparse writes.
4. Fold stick conversion, then prove ranges across ticks and imports. Tile disjoint arrays. Use my split for wide velocities and coefficients in [0,1].
5. Round variable divides with carry after checking real traces. In 01, 2,048 pairs repeated gave 1.62 [1.60–1.64] → 1.68 [1.67–1.71] ns (56% busy), zero actual ties. At 65,536 pairs with repeats divided by 32, 5.26 [5.22–5.36] → 1.68 [1.66–1.70] (44%). This reconciles Gemini's loss with my long-trace win.
6. Cache push templates per prepared program after rejecting overlapping patches.
7. Use my first fit with masked tails and rollback tests.
8. Batch consecutive draws once streams land, with lane rotates and final state checks. Eight total draws lost.
9. After snapshot base validation, compare 04's sparse XOR masks with my grouped differences on identical traces and encoded sizes.
