## L1 · High · Ambiguity — duration and availability of world data

**Conflict.** `spec/lang.md` §8, Data, promises the same bytes on every tick. `spec/input.md` §2 permits a change of digest on a later tick. Does "every tick" span a resumed run, or just a single execution of the node?

**Evidence.** `src/puckc/running.puck`, `give_data`, replaces or removes existing named inputs on a later invocation. `src/node/scheduler.puck`, `open_all_data`, opens the boot list once. `put_data` and `put_route` compare the selected digest with saved state. `src/node/inputs.puck` applies the new route. `show_data` supplies an empty view if that digest is unavailable in the open table. `cases/given-data.puck` also passes different data on two calls to `tick`.

**Example and consequence.** Resume a saved map with a different `--data map=...`. A world that cached dimensions on its first tick could use them with different bytes. To reproduce a historical tick, retaining only the current file can be insufficient. This trace establishes routing behavior. It does not establish whether a particular replay entry point admits missing objects.

**Decision.** Pin data to the world for its lifetime and require a fresh instance for changes, or define data as immutable per digest and specify when a new digest takes effect. Pinning simplifies caches but precludes updating maps in place. I recommend per-digest immutability with explicit routing boundaries, validation of all replay dependencies and a distinct missing-object error. Reserve an empty input for intentional absence.

## L2 · Medium · Confirmed discrepancy — introductory syntax conflicts with language rules

**Conflict and evidence.** Three entries in `spec/syntax.md` disagree with `spec/lang.md` and the compiler.

- The types row calls `'a'` a `u8`. `lang.md` §1 calls it a bare integer. `src/compiler/words.puck`, `letter_worth`, emits digits and `src/compiler/checker/expressions.puck`, `literal`, passes kind `.none`. ASCII limits the literal's value, not its integer type.
- The Boolean row shows `a and b or not c`. `lang.md` §4, Operators and loops, and `src/compiler/grammar.puck`, `note_unclear` and `tell_unclear`, require parentheses. `cases/refused/S010-1.puck` expects the diagnostic for this mix.
- The storage note rules out copying objects with arrays. `lang.md` §6 distinguishes whole assignment from returning such a value. `src/compiler/checker/copies.puck`, `whole`, calls `Bulk.copy` after checking type, embedded views and population restrictions. Passing a struct by address, as in `cases/arrays-by-value.puck`, is a different operation.

**Consequence.** A reader may predict the wrong inferred width, copy an expression the parser rejects, or avoid a valid assignment.

**Decision.** I recommend aligning the guide with the detailed rules, using `u8('a')` for an explicitly typed value, `(a and b) or not c` and an explanation of assignment versus argument passing. Adopting the guide's semantics would require changing literal inference, parser diagnostics and bulk assignment behavior, with effects on existing programs.

## L3 · Medium · Ambiguity — arrays inside seat records

**Conflict.** `spec/lang.md` §3 says to use an array-free record for a single seat. Readers could take this as a restriction on all seat types. `spec/input.md` §7 explicitly accepts `Datagrams.Batch`. `src/compiler/worlds.puck`, `is_seat`, calls `src/compiler/interfaces.puck`, `is_given`, which admits array storage. `cases/seat-with-arrays.puck` declares exactly this seat and reads the first byte of its first datagram.

**Consequence.** Applying the apparent restriction to every seat would exclude an existing network input type. Assuming all structurally valid records can be populated by a live device would also conflict with `input.md`.

**Decision.** Recommend stating which layouts a seat may carry separately from the named types a live device supplies. If array-free is a design requirement for custom seats, make the exceptions explicit and enforce them. The latter introduces separate rules for built-in inputs.

## L4 · Medium · Missing documentation — draw counts silently capped

**Boundary.** `spec/lang.md` §1, Passes, shows `draw` and `instances` without a source upper limit. `spec/frame.md` §4 specifies positive `u32` counts. `src/compiler/checker/passes.puck`, `count` (75–86), tests `1..=greatest(u32)` then returns at most `greatest(i32)`. `settings` applies this to both counts. `src/compiler/checker/checker.puck` (370–372) serializes those values and `src/compiler/composer.puck` (991) consumes them. The cap affects the actual count as well as the inferred range of the signed shader index.

**Example and consequence.** For `draw 3, instances = 2147483648`, this path emits 2,147,483,647 instances without a range error. An author cannot tell from the declaration how many instances the frame will request. This is a source-to-metadata trace, not a GPU workload.

**Decision.** Recommend rejecting counts beyond an explicitly chosen source limit with a diagnostic. This preserves current index analysis and avoids silent loss. Alternatives are to preserve the entire wire range and change index semantics, or to require saturating semantics, which gives less feedback.

## L5 · Low · Missing documentation — recursion through a function table

**Boundary.** `spec/lang.md` §4 describes a 65,536-call depth limit and the maximum of compatible formulas for table entries. `src/compiler/checker/dispatches.puck` constructs the selector and `src/compiler/checker/recursion.puck`, `hold` and `deepest` (169–217), double the maximum for a recursive component containing a selector. `cases/recursive-choice.puck` and `cases/tables-of-functions.puck` illustrate the individual mechanisms.

**Example and consequence.** A decreasing formula with maximum 32,769 that goes through such a selector can exceed the checker’s 65,536 limit despite the source depth fitting it. The checker emits `E017`, which can surprise someone refactoring direct recursion into a table.

**Decision.** Recommend identifying this as a checker resource limit with an example. Defining it as a permanent language rule would tie implementations to the current dispatch strategy. An alternative is to remove the extra active frame before enforcing the source limit.

## L6 · Low · Confirmed discrepancy — when view equality needs the library

**Rule and implementation.** In `spec/lang.md`, Built-ins, view comparison requires `Views.equal` for variable lengths or more than 32 bytes. `src/compiler/checker/places.puck` (49–55) marks fixed lengths. `src/compiler/checker/alike.puck`, `same` and `shows` (31–34, 98–137, 186–206), can compare known lengths inline up to 128 bytes when either operand is fixed-size, or up to 32 otherwise. A known length on just one side can suffice, since the generated code checks lengths before reading. The implementation link was corrected to the file that controls the thresholds.

**Example and consequence.** Two `[u8; 64]` parameters can take the inline path. The stated rule mispredicts dependencies and generated code for standalone modules.

**Decision.** Recommend documenting length and content equality separately from the current lowering thresholds. Making 32 bytes mandatory would simplify the rule but change code generation and library dependencies.

## L7 · Medium · Confirmed discrepancy — population capacity differs by a factor of eight

**Rule and implementation.** `spec/lang.md`, Populations, caps capacity at 131,072. `src/compiler/checker/expressions.puck` (874, 960), `checker/types.puck` (541) and `checker/peopled.puck` (212–214) all use `Measures.most_slots`. `src/std/contracts/measures.puck` (13, 135–143) defines it as 2²⁰, or 1,048,576, and sizes the pool subject to aggregate layout limits. `src/std/contracts/layouts.puck` and the allocation logic in `src/std/collections/populations.puck` use that representation. `spec/layout.md`, Pools, handles, generations, describes the resulting storage.

**Example and consequence.** A state population of 131,073 small records is over the published cap but below the checker and layout slot limits. Whether the total allocation fits the world's budget or a test's stack is a separate check. A tool that uses the published cap could reject a layout produced by the compiler.

**Decision.** Recommend agreeing on one language limit shared with the layout library and documenting size and budget checks separately. Keeping the smaller source limit would require explicit enforcement and a decision about loading larger existing layouts.

## L8 · High · Confirmed contradiction and suspected issue — views at the world input boundary

**Rules.** `spec/lang.md`, Proofs and lifetimes, excludes views from inputs. Data explicitly binds `[u8]` and Ports describes read-only views for sampled arrays. `cases/given-data.puck` reads a byte input and temporarily stores it in a struct. This conflict with the general exclusion is confirmed.

**Implementation.** `src/compiler/checker/feeds.puck` (99–144) handles the optional array and byte view paths separately. The latter checks for a plain one-byte, read-only, unsized element representation. `src/compiler/worlds.puck`, `is_data`, checks for a view. `src/compiler/composer.puck`, `data`, records key and offset. `src/node/plans.puck` (602–605, 972–976, 1004–1012) and `src/node/scheduler.puck` (1572–1582) expose an address and byte length. These paths do not appear to validate a narrower per-element domain.

**Example and consequence.** The guide both excludes and demonstrates `input map: [u8]`. It also leaves unclear whether other one-byte domains are eligible. If a narrower domain survived all preceding checks, arbitrary file bytes would not necessarily satisfy it. Acceptance of such a declaration through every stage remains unverified.

**Decision.** Recommend explicitly listing borrowed, read-only input exceptions, their lifetimes and the permitted element type. Require plain unrestricted `u8` for external files, or specify decoding and validation for each other supported domain. Restricting the type is simpler. Accepting further types needs defined failure semantics.

## L9 · Low · Missing documentation — upper limit on waits

**Boundary.** `spec/lang.md`, Scripts, requires at least one tick and specifies rounding. `src/compiler/checker/statements.puck`, `lasting` (3351–3397), requires a `u32` tick count and checks that the rounded upper bound of a seconds expression also fits that type. `src/compiler/checker/tell_ranges.puck` (169–198) diagnoses values beyond 4,294,967,295 ticks. `until` durations use the same calculation.

**Example and consequence.** A wait of 4,294,967,296 ticks exceeds the checker limit even though its saved deadline is a `u64`. Authors may need to split a wait or narrow its argument range.

**Decision.** Recommend specifying the checker limit separately from the deadline representation. Supporting longer waits would require revisiting `ticks_left`, saved progress and display sampling.

## L10 · Low · Ambiguity — effects of pause across targets

**Conflict.** `spec/lang.md`, Memory and processors, describes `pause()` as passing time and giving the core to another thread. `spec/pir.md`, Steps not every processor has, distinguishes targets. `src/compiler/selection.puck` (4146–4147) emits a processor pause. `src/compiler/interpreter.puck` (1982–1985) and `src/compiler/wasm_code.puck` (772) treat it as a no-op. `cases/pause.puck` checks preservation of values and iterations.

**Consequence.** A wait loop cannot rely on `pause()` to yield execution to a particular thread or guarantee a delay across targets.

**Decision.** Recommend describing a processor hint with no timing or scheduling guarantee and cross-referencing the target differences. A guaranteed yield would require separate scheduler behavior and platform support.

## L11 · Medium · Missing documentation — ownership on resize

**Boundary.** `spec/lang.md`, Room from a source, specifies the same source, prefix preservation, zero fill, freeing on zero and failure leaving the old view intact. `src/std/memory/memory.puck:13–25` also requires the entire view and the same element type. A successful resize can move the allocation, even on shrink. The source contract permits only the returned view after success. An empty old view requests a new allocation.

**Evidence and consequence.** `src/std/memory/heaps.puck:615–644` can copy the prefix to another block and free the old one. Crossing the large-allocation threshold can fail even on shrink. `src/std/collections/growable.puck:62–84` passes the whole block and keeps the old view available on failure. Resizing just the first eight elements of a sixteen-element block would give the allocator an incorrect old size. Keeping a pointer to the original first element across a successful shrink could leave it referring to released storage.

**Decision.** Recommend documenting ownership and aliasing preconditions separately from recoverable allocation failures. Enforcing whole-allocation provenance in the checker or at run time would provide stronger diagnostics but requires tracking more than element type, address and length.

## L12 · Medium · Confirmed discrepancy — integer division in range proofs

**Rule and implementation.** `spec/lang.md`, Proofs and lifetimes, claims `k * (x / k) <= x` and treats `>> 2` as `/ 4` without constraining the sign of `x`. `src/compiler/checker/learned.puck:408–421,1138` requires a nonnegative integer dividend and a positive constant divisor for this inference. It recognizes right shifts by constants from 0 through 62. See the signed division and shift rules in `spec/arithmetic.md`, Integers, and the corresponding operations in `src/compiler/evaluator.puck`. `cases/last-remainder.puck` and `cases/least-dividend.puck` exercise related boundary behavior.

**Example and consequence.** For `x = -3` and `k = 4`, truncation toward zero gives `4 * (-3 / 4) = 0`, greater than −3. Sign extension gives `-3 >> 2 = -1`. Applying the rule to a signed range can yield an invalid bound or an unexpected rejected access.

**Decision.** Recommend stating the nonnegative dividend and positive constant divisor preconditions. A general signed rule would need separate inequalities for the two signs and a correction for shifts of negative values. Changing rounding would affect existing arithmetic and replay.

## L13 · High · Confirmed discrepancy — a workload cannot sample the full integer range

**Rule and implementation.** `spec/lang.md`, What a function usually gets, promises uniform draws over declared ranges for workload inputs. `src/compiler/checker/examples.puck:241–249` and `src/compiler/kinds.puck:62,124` admit 256-bit integers. `src/compiler/drawn.puck:128,225,322–333,410–421` treats a scalar as one item even when its representation occupies multiple words. `src/compiler/workloads.puck:55–82,266,299–306` builds one offset per item from five 32-bit draws and uses the offset directly for a full-width range. For smaller domains it reduces modulo the number of values, which in general also introduces bias.

**Example and consequence.** An unrestricted `u256` parameter never reaches 2¹⁶⁰. A branch requiring any of its top 96 bits to be set never runs in that workload. This can distort branch frequencies and the usual cost in `spec/budget.md`, section 2. The issue concerns estimates. It does not establish a change in simulation results. Compare the narrower workloads in `cases/workloads-beside-a-number.puck`.

**Decision.** Recommend generating a full-width candidate deterministically and using unbiased range reduction. Add coverage for a branch above 2¹⁶⁰ and reassess affected estimates. Alternatively, restrict unsupported workload ranges or explicitly specify approximate sampling. The former reduces expressiveness and the latter would still leave whole branches unrepresented.

## L14 · Medium · Confirmed discrepancy — exhaustive and sampled property counts

**Rule and implementation.** `spec/lang.md`, Documentation, promises exhaustive testing through 400 inputs regardless of execution cost, an initial 400 draws otherwise, and `X004` when fewer than 32 can be made. `src/compiler/tried.puck:38–62,664–695,733–749` distinguishes complete enumeration from generated inputs. The scarcity error requires a failed attempt to generate an input on the sampled path. Without machine code, interpreter limits can cut even an enumerated run short. `src/compiler/drawn.puck:450–465,1060–1084` adds known values to the initial 400 for a single scalar before generating other edge cases.

**Example and consequence.** `cases/carries-side-by-side.puck:153` has only 3 × 3 × 2 = 18 inputs. Exhausting them is allowed. Authors can't infer the guaranteed test count or whether a small domain is an error from the published thresholds.

**Decision.** Recommend separating exhaustive coverage from the minimum number of successful draws and describing the step limit, native fallback and cutoff report explicitly. State whether 400 is a sample size or a total including known inputs. Strict counts would simplify reasoning about coverage but require a policy for very slow blocks and preserving small-domain tests.

## L15 · Low · Confirmed discrepancy — operator rule parameters have separate limits

**Rule and implementation.** `spec/lang.md`, Operator rewrite rules, says there is no limit beyond 64 terms per side and six commutative operators on the left. `src/compiler/rules.puck:79–87` reserves 11 letters for constants and 15 for other values. `src/compiler/checker/rule_lines.puck:116–142` assigns distinct letters from those sets for the entire block. Exhaustion produces `.too_many` in `src/compiler/checker/tell_declared.puck:670–671`. See `src/std/maths/operatorrules.puck` and `cases/rules.puck` for rule syntax.

**Example and consequence.** A block with 12 distinct constant parameters exceeds the encoding limit even when each rule fits the stated term and operator counts. Splitting those rules into separate blocks may be necessary.

**Decision.** Recommend documenting the parameter limits as current implementation constraints and distinguishing them from pattern depth. Removing the caps would require a different representation but would permit larger blocks.
