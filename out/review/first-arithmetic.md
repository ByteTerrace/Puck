# Arithmetic, proofs and cost estimates: independent challenge

Probes named below lie in `<scratch folder of the reader>\first-arithmetic\` and ran with `puckc.exe check` alone. The seed is somewhat older than the checker sources (see the notes), so a probe supports the source reading and does not replace it.

### A1 · Least fixed-point rank
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: original `spec/arithmetic.md:176`, original `spec/lang.md:869-872`, `src/compiler/checker/ranks.puck:36-57`, `src/compiler/closed.puck:518-546`, `src/compiler/checker/opens.puck:206-217`, `src/compiler/evaluator.puck:40-46`, `cases/ranks.puck:24-51`, `src/std/collections/sorts.puck:56,153`, `probe_a.puck`
- Reasoning: The word is the raw value with bit 63 turned. Least `fixed64`: -(2^63 - 1) = 0x8000000000000001, xor 2^63 = 1, not 0. `fixed32` is accepted, though neither page lists it, and is widened first: -(2^31 - 1) = 0xFFFFFFFF80000001, so its least rank is 0x7FFFFFFF80000001, near 2^63 and not near 0 (the audit gives no number for this larger gap). `unit64` does give 0. The probe confirms all three. `cases/ranks.puck` asserts `rank(least(T)) == 0` for integers only.
  The stated consequence is weak: the result range for fixed point is all of `u64` (`ranks.puck:32,47-54`), so a table index still needs a proof, and the library's two uses rely on order alone. The promise that matters, `a < b` exactly when `rank(a) < rank(b)`, holds.
- Recommendation: Keep the mapping, as the audit says. Limit "the least value gives 0" to signed integers and `unit64`, add `fixed32` to the list, and give the two least fixed-point ranks. Normalizing costs a step per element in every sort and gains nothing.

### A2 · A signed saturation example is not a bound
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: original `spec/arithmetic.md:66-68`, original `spec/lang.md:769`, `src/compiler/evaluator.puck:46,538-548`, `cases/unit64-ends.puck:5-14`, `probe_sat2.puck`
- Reasoning: `sat(w / u)` lies in [-2, 2 - 2^-62]. With a = -1 and w = 0 the product is 0, and 0 > 2a = -2. With factor -2 it is +2, further above. The probe confirms 0 and 2. In magnitude it holds: |raw a × raw s / 2^62| ≤ 2|raw a|, a whole number, so neither RNE nor saturation can pass it. The sentence illustrates that the factor stops at its end, and "at most twice" can be read as magnitude. No proof rule in the checker rests on it.
- Recommendation: Say "at most twice `a` in magnitude" in both places. The audit's extra words on the asymmetric upper end are unnecessary there, since §2's table has them.

### A3 · What does a FIX code identify?
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: original `spec/arithmetic.md:84,92,96,116,118,155,162-166,180`, original `spec/pir.md:156,161`, `src/compiler/evaluator.puck:48-60,184-187,549-576`, `src/compiler/interpreter.puck:2010-2012`, `src/compiler/checker/tell_math.puck:22-36,117-127,262-290`
- Reasoning: No `FIX0n` string exists in `src`, `tools`, `cases` or `explain`, whereas the neighbouring PIR codes do stand in `src`. The evaluator gives `none` and the interpreter one `.refused` for all of them. The page itself separates layers in one place ("`R007` in source, `FIX06` in the evaluator"), which makes it a promise about the evaluator that the code does not keep, more than an open ambiguity. `LAY10`, named beside `FIX01`, is absent from `src` too, which the audit misses.
  Every invalid case is still refused, and a source author gets an R or T code (`R002` for a zero divisor). Only somebody who searches for a FIX code is misled.
- Recommendation: Simpler than a mapping table: delete the FIX codes, name the source code where there is one, and say once that the evaluator gives no answer for the rest. Separate tagged failures have no consumer.

### A4 · Width of integer square root
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: original `spec/arithmetic.md:148-150,168`, original `spec/pir.md:176-182`, `src/compiler/checker/natives.puck:373-393`, `src/compiler/checker/wordwise.puck:138-154`, `src/compiler/checker/tell_types.puck:359-368`, `src/compiler/shader_math.puck:279-296`, `probe_a.puck`, `probe_wide.puck`
- Reasoning: `Wordwise.root` refuses `a.kind.bytes() > 16`. The probe takes `u32` and `u128` and refuses `u256` with `T001` "`isqrt` needs an unsigned integer of at most 128 bits". `popcount`, `lzcnt`, `tzcnt` and `min` accept `u256`, so `isqrt` is a true exception in a table under a heading that reaches 256 bits. No other page states the limit. It is missing documentation, not an ambiguity: code and message agree and say exactly what is allowed, at compile time.
- Recommendation: The audit's is right: add "of at most 128 bits (`T001`)" to the row. No caller needs a 256-bit root.

### A5 · Draw implementation attribution
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: original `spec/arithmetic.md:184,206-218`, `src/compiler/drawn.puck:1-14,1019-1035`, `src/compiler/checker/draws.puck:219-257`, `src/std/procedural/philox.puck:1-48`
- Reasoning: `Drawn` makes inputs of test blocks and seeds `SplitMix64.Stream`. It contains no Philox. The draw of a simulation is emitted by `draws.puck` from the constants of `philox.puck`, whose rounds match the formulas of §4 (p0 = M0 c0, p1 = M1 c2, key stepped before each later round, block `j >> 2`, word `j & 3`).
- Recommendation: Simpler than explaining two generators: delete the last sentence. §4 already links Philox in its first line and the compiler's `draws.puck` above.

### L12 · Integer division in range proofs
- Verdict: partially upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: original `spec/lang.md:1312-1313`, `src/compiler/checker/learned.puck:383-421,1138-1143`, `src/compiler/evaluator.puck:549-552,575`, `probe_l12.puck`, `probe_l12s.puck`, `probe_l12n.puck`
- Reasoning: Stands: the rule lacks its precondition. For x = -3, k = 4: -3 / 4 = 0 and 4 × 0 = 0 > -3. `-3 >> 2` = -1, so `>> 2` is not `/ 4` there. `quotient` asks for a dividend of at least 0 and a constant divisor above 0. The bullet just before it in the page does say "For `a, b >= 0`", this one does not.
  Falls: the consequence "can yield an invalid bound" is a reader's only. The checker applies nothing to a signed range (it reports -1996..=1999 for `x - x / 4 * 4` with x in -1000..1000), so no false proof arises. "Leaves out less than `k`" and "at most 7 turns" also hold for negative x (the range `0..-3` is empty).
  The visible effect is a refused proof: `for k in 0..n / 64` with a possibly negative `n: i32` gives `R001`, and with `n: i32 in 0..` it passes.
- Recommendation: Put "For `x >= 0` and a constant `k > 0`" in front of the bullet. No general signed rule: it would add cases for no known caller.

### L13 · A workload cannot sample the full integer range
- Verdict: partially upheld
- Confidence: high
- Severity: High -> Low
- Sources: original `spec/lang.md:1735-1738`, `src/compiler/workloads.puck:56-84,289-303`, `src/compiler/drawn.puck:128-139,225-226,323-333`, `src/compiler/checker/examples.puck:241-250`, all `workload` headers of `src`, `worlds`, `cases`, `tools`, `explain`, `examples`, `design`, `probe_l13.puck`
- Reasoning: Stands: five 32-bit rolls give n < 2^(5 × 32) = 2^160, and `one.span == greatest(u256)` returns n as it is. The checker accepts `u256` and `i256` parameters (probe). It is worse for `i256`, which the audit misses: low = -2^255, so every draw lies in [-2^255, -2^255 + 2^160) and is negative. Any range of more than 2^160 values is cut the same way.
  Falls: the bias of the reduction is no practical defect. For N values the relative error of a probability is at most N / 2^160: about 2^-96 for 64 bits and 2^-32 for a range within 128, invisible in 1,000 cases. Full `u128` has none, as 2^128 divides 2^160.
  Severity: the High class asks for effects on recovery, determinism, ownership, interoperability or a materially wrong result. This feeds advisory estimates alone. No workload in the checkout draws even a 128-bit integer, so no published line is affected, and an author can draw two `u128` and join them before the call (accepted by the probe).
- Recommendation: Not a reworked generator with unbiased reduction. Roll eight words instead of five where the range has more than 2^128 values, which keeps every draw and every line of `prices.txt` as it is, and add one case with a branch on the top bit. "Reassess affected estimates" is then empty.

### W01 · No aggregate longest-tick calculation in composition
- Verdict: partially upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: original `spec/budget.md:9-11,36-41`, `src/compiler/composer.puck:16-35,438-472,934-935,1002,1220-1270`, `src/puckc/ticked.puck:59-80,180-215`, `spec/prices.txt:1534-1549`
- Reasoning: Stands: the composer has no cost model (it imports neither `Costs` nor `Priced`) and sums stack, frame operations and memory only. The link is wrong, and no code found adds a call per possible asker or one more for a deferred answer.
  Falls: that there is only a per-function model. `Ticked.price` runs each world for 600 ticks and adds, over all seated instances, the counted cost of `tick`, once as usual and once as longest (`longest = sat(longest + sat(b.counted(symbol, true, cores) * times))`). `puckc prices` publishes this as lines such as `world cells  2099.9  30313.6`. So a whole-tick estimate exists and has a home, which the audit does not mention.
- Recommendation: Do not remove the whole claim as the audit proposes. Point it to `src/puckc/ticked.puck` and the `world <name>` lines, say that the world runs alone without input, and drop the askers and deferred answers, or have `Ticked` add them. The composer and the plan need no change.

### W02 · Outside-pool memory
- Verdict: upheld
- Confidence: medium
- Severity: Low -> Low
- Sources: original `spec/budget.md:135-139`, `src/stub/linux/os.puck:517-534`, `src/stub/win/os.puck:541-548`, `src/stub/host.puck:342-363`, `src/node/scheduler.puck:437-444`; search of `src`, `tools`, `design`, `cases` for `PrivateUsage`, `smaps`, `Private_Clean`, `Private_Dirty`, `GetProcessMemoryInfo` (no hit but the page itself)
- Reasoning: Nothing in the tree computes or shows the figure, so the section describes a measurement by hand and does not say so (100 - 60 = 40 MiB is right). Beyond the audit, the formula suits Windows better than Linux: Windows charges a commit at once, while `commit_pages` on Linux is an `mprotect` that touches nothing, and `Private_Clean + Private_Dirty` counts resident pages only. With 60 MiB committed and 20 MiB of it touched, the difference comes out 40 MiB too low, and can be negative.
- Recommendation: Label it as a manual estimate, as the audit says, and for Linux subtract the resident private pages of the pools' own mappings (`smaps`), not committed bytes. Deleting §6 is a fair alternative, as nothing depends on it. Counters in the engine are not worth it.

### W03 · Loop model uses elements and a wider sample range
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: original `spec/budget.md:58-64`, `src/compiler/priced.puck:417-484`, `src/compiler/costs.puck:37-42,1811-1836`, `src/compiler/call_times.puck:54-88`, `src/puckc/README.md:152-164`, `spec/prices.txt:1-12`
- Reasoning: The samples are elements: 100, 200, 300, and 25,600, 51,200, 76,800 where a turn takes more than one (`taken > 65536`, a 16.16 number). At 64 a turn that is 25600 / 64 = 400, then 800 and 1,200 turns, so "100, 200 and 300 iterations" is right only for one element a turn. The audit counts two regimes and there are three: a loop that ends by its data is priced at 10 and 20 turns (`by_turns`), which the page omits as well.
  The code is as intended and `src/puckc/README.md` describes elements, "by 64", 25,600 and the 10 turns correctly. One sentence of the page is wrong, and no published time is.
- Recommendation: The audit's is right. Name all three regimes, or shorter: say "elements" and link to the README's price board, which already has them.

## Totals

| Verdict | Count | IDs |
|---|---|---|
| Upheld | 7 | A1, A2, A3, A4, A5, W02, W03 |
| Partially upheld | 3 | L12, L13, W01 |
| Overturned | 0 | |
| Duplicate | 0 | |
| Unresolved | 0 | |

Severity: lowered from High to Low: L13. Lowered from Medium to Low: A1, A3, A4, L12, W01, W03. Unchanged at Low: A2, A5, W02. None raised.

## Notes for the consolidator

- All ten are corrections of text but L13, which also has a small fix in code. None shows a wrong result in simulation or an unsound proof.
- L13 should leave the audit's list of high-priority findings and its opening item 4, which asks for a decision on how workloads sample wide integers. None is needed.
- `LAY10` stands in `spec/arithmetic.md` and `spec/layout.md` and not in `src`, like the FIX codes. Decide A3 together with the audit's similar entry on codes that name a class and are never reported.
- `spec/abi.md` says that `commit` will "touch Linux pages". `src/stub/linux/os.puck:522-524` calls `mprotect` and touches none. This is outside my group and I followed no further than `scheduler.puck:440-444`.
- Revised text: the edit carried over the faulty sentences of all ten findings unchanged in substance. In `spec/budget.md` the new table of marks explains `by N`, while the paragraph above it still says "100, 200 and 300 iterations", so the page now disagrees with itself (W03). It also omits the `world <name>` lines (W01).
- The seed lags the sources in one place: `sat(w * 3)` on `unit64`, which `spec/lang.md` allows and `src/compiler/checker/expressions.puck` handles (`saturated`), is refused by `bootstrap/seed/puckc.exe` with the older text of `T019`. Probes by other readers on newly merged rules can mislead for the same reason.
- Not checked: no estimate was run (`puckc prices` and `ask` are outside the brief), so L13, W01 and W03 rest on reading the code and the stored `spec/prices.txt`. No private memory was measured for W02.
