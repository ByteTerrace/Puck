# Composition, layout and migration · challenge of W06, W07, W09, W10, W11, W12, W13, W14

Probes: four small files checked with `bootstrap/seed/puckc.exe check`, all in `<scratch folder of the reader>\first-composition\`, with `PUCK_KEPT_AT` set there too. Nothing was built, played or launched.

### W06 · The v1 plan target list omits WebGPU
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: original `spec/plan.md` §2 (frame programs row), `spec/frame.md` lines 3 and 104 and `spec/web.md` line 153 (original); `src/puckc/builds.puck:1247`, `src/compiler/composer.puck:938-940,1003-1017`, `src/node/plans.puck:242-246`, `src/gpu/web/card.puck:82`, `src/gpu/vulkan/card.puck:54`, `src/std/contracts/frameprograms.puck:8-9`
- Reasoning: The table says "v1: target 1, SPIR-V". A web build writes target 2, and the web node takes only 2. The composer writes no program or exactly one, and the node refuses more than one, or another target, as `.unsorted` (`PLN09`). `frame.md` line 3 ("one frame program per GPU code target") feeds the wrong reading that a plan may hold both. Nothing in the engine reads the table, `frame.md` §4 already gives both values, and writer and reader agree, so the harm is a stale parenthesis.
- Recommendation: The audit's is right: "none when headless, else one: 1 SPIR-V or 2 WGSL". Correct the first sentence of `frame.md` in the same edit. Do not design multi-target plans for this.

### W07 · Ordering inside the world block
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/layout.md` §6 (both texts), `spec/plan.md` §2; `src/compiler/composer.puck:252-268,562-624,679-702,934`; `src/compiler/derivation.puck` (`in_flight`, `rows_over`); `src/node/plans.puck` (`placed`)
- Reasoning: Ports are sorted by declared name, and an ask's member is named `ask_<n>_<world>_<export>` afterwards. The example holds: ports `a`->`W.z` and `z`->`W.a` give the fields `ask_1_W_z`, `ask_1_W_a`, which is not key order. Seats, ports and answers have no such split, because their prefix is constant. `data_<name>` comes after the answers, and the spec gives neither the prefix nor the place. No composer code sets `plan.previous`, so `prev_<i>` is a format that is read and never written. The consequence is small: every offset stands in the plan, the node checks order by the plan's keys only, and a migration matches members by key. Only a second composer would need the rule.
- Recommendation: State the existing order (asks by port name, then `data_<name>` by name) and that no composer emits `prev` copies today. Do not re-sort by generated identity. A simpler alternative for `prev`: remove the shadows from the spec, `Plans` and the scheduler until something writes them, since the project keeps no compatibility.

### W09 · Compiler and node accept different layout encodings
- Verdict: partially upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/layout.md` §4 (`LAY99`); `src/std/contracts/layouts.puck:137-178` (`open`); `src/compiler/layout_writer.puck` (`check`, `in_order`, `write_part`); callers `src/compiler/derivation.puck:177-187`, `src/compiler/composer.puck:292,946`, `src/compiler/replays.puck:31`, `src/node/scheduler.puck:604-616,748-757`; probe `zerorun.puck`
- Reasoning: What stands: `Layouts.open` does not enforce canonical bytes. The probe confirms the example: a `u8` field with a default run of one zero opens with `.none` and gives the same value as no run. What falls: "compiler and node accept different encodings". `LayoutWriter.check`, the strict reader, is called by nothing but the example in its own file. Everything that opens a descriptor, compiler and node alike, uses `Layouts.open`, and everything that writes one uses `LayoutWriter`, which never writes a zero run. So two encodings need a foreign writer. "Unnecessary migrations" is also loose: other layout names give another arena digest, and without a program for that the node refuses with `PLN10`.
- Recommendation: Not two readers with shared fixtures. Say in §4 that canonical form is a duty of the writer, that readers check bounds and values, and that the node gives `LAY99` only for bytes left over. Then either use `LayoutWriter.check` once where a foreign plan enters (publishing) or delete it.

### W10 · Joint edits can diverge after their first ticks
- Verdict: partially upheld
- Confidence: high on the behaviour, medium on how the words are meant
- Severity: High -> Low
- Sources: original `spec/plan.md` §4 (step 1 and "A tick that fails"), original `spec/input.md` §6; `src/node/scheduler.puck:2147-2166,2288-2316,2342-2365,2455-2521,3349-3354,3790-3803,1186-1232,1457-1470,4514-4550`; `src/node/README.md:16-27`
- Reasoning: The behaviour is as described: preparation and migration are all-or-none, and first ticks commit or roll back for each world. The text already says so by contrast: "A failed first tick rolls back the switch. A fault in `migrate` refuses the joint edit." Just before that it says that a fault stops that world, other worlds continue, ports reading it return `none` and questions wait. The claimed harm does not follow from the split: B is stopped whether or not A keeps its plan, so the pair cannot talk under all-or-none either. The mixed state is handled: `fail_tick` relinks names, ports and asks bind only on equal layouts, a mismatch is logged (`NOD30`), and the next edit retries B from its last good tick. Scheduled switches are for one world at an exact tick, and `unfit` leaves them out of an edit. Only "live offers alone form an edit" has to be inferred.
- Recommendation: One sentence in step 1: "Co-edited worlds migrate and switch together or not at all. From then on a failed first tick rolls back only its own world. Scheduled switches are not co-edits." No staging and no new recovery protocol. This needs no design decision and can leave the High list.

### W11 · Migration control-flow bounds are incomplete
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/plan.md` §6 op 11; `src/std/contracts/migrations.puck:59-108,145-222,247-292`; `src/std/contracts/blueprints.puck:257-267`; `src/node/plans.puck:408-431`; `src/compiler/derivation.puck:554-581,717-733,768-771,805-812,852-863,1042,1127`; probe `nested.puck`
- Reasoning: Both halves run as claimed. `repeat 1 { repeat 2 { copy } }` followed by a copy passes `take_program` and `reads`, `run` returns true, and the last copy never runs, because the inner repeat takes its body from the count of steps left a second time. `repeat 1 { unless (false), skip 1 }` followed by a copy also passes and skips that copy. So the result is a silently wrong state, not only an odd reading. Against the severity: the sole producer closes each head around the steps it wrote (`finish`) and never opens a repeat while `repeating`, so neither form is emitted. `run` checks its slices, and a plan names machine code anyway, so nothing is gained by forging one.
- Recommendation: Right, and cheap: in `next` test `op.under > 0` instead of `op.turns > 0` for a nested repeat (it must be read before the decrement), refuse `unless` with `ops > under` inside a body, and refuse a body or skip longer than the steps left. Both readers share this decoder, so one change covers them. The two probe programs can serve as its examples.

### W12 · Composition and loading have different capacity limits
- Verdict: partially upheld
- Confidence: high on pools and nesting, medium on what a deep state says at a recompose
- Severity: Medium -> Low
- Sources: `src/stub/plan.puck:17,85-134`; `src/compiler/worlds.puck` (`budget`, `limit`); `src/std/contracts/layouts.puck:88,297-435`; `src/node/scheduler.puck:604-616,710,752`; `src/node/refusals.puck` (`nested`); `src/compiler/derivation.puck:177-187,1281-1306`; `src/compiler/composer.puck:1055-1057`; original `spec/lang.md:323`, `spec/budget.md` §5; `src/os/win/node.puck`; probes `pools.puck`, `deepb.puck`, `deepc.puck`
- Reasoning: Probed: `check` accepts a node with 65 pools and world states 20 and 60 structs deep. By reading, the stub calls the first plan damaged above 64 pools, and `Layouts.open` refuses nesting beyond 16. A first composition opens no state type, so a deep state reaches the node, which refuses it with a clear message (`NOD02`). A recompose that changes such a state fails in `Derivation.derive`, which the composer reports as lack of memory. What falls: the limit of four terms in a fact is documented (`lang.md`: "at most four different names"), as is the table of 4,096 worlds. The audit missed the stub's limit of 4,096 code entries. The Windows node declares six pools, and more names need an entry module that asks for them, so the pool example is contrived.
- Recommendation: Skip the general "producer limits for portable plans". Have the checker refuse a state nested beyond `Layouts.deepest`, where the author can act. Put the stub's four limits (4,096 codes, 65,536 blocks, 256 targets, 64 pools) in one line of `plan.md` §2, and let `Worlds.budget` refuse a 65th pool.

### W13 · Function-body digest has no identified consumer
- Verdict: partially upheld
- Confidence: high that a consumer exists, medium that the sentence was written for it
- Severity: Medium -> Low
- Sources: original `spec/plan.md` §1; `src/compiler/sessions.puck:1140-1150,1194-1232,1729-1735`; `src/compiler/pir_text.puck:1164-1175`; `src/std/kept/keptdigests.puck:15-26`; `src/compiler/images.puck:220-233`
- Reasoning: The central claim, that no path produces such a digest, falls. In the key of a checked module stands `KeptDigests.hash(s.lend(made.lent), digest)` (`sessions.puck:1732`). `lend` prints as PIR a module of the borrowed functions and all that they call: a `module` line, LF, then the functions. The audit cites this very function (1205-1231) as printing "for another purpose" and missed the caller that hashes it. What stands: the sentence describes it badly. The header is the fixed name `lent`, the real module names stand in the function names, the digest is XXH128 and not SHA-256, and the link to `images.puck` leads to code that hashes no PIR.
- Recommendation: Do not delete the idea as unused. Replace the sentence with: the key of a checked module that borrowed code covers the printed PIR of that code and its callees; link `sessions.puck`; call it a private cache key. No separate protocol is needed.

### W14 · Plan validation depends on the reader
- Verdict: partially upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/plan.md` §§2, 7; `src/node/plans.puck:215-254,457-545`; `src/std/contracts/blueprints.puck:297-345`; `src/stub/plan.puck:65-134`; `src/stub/map.puck:59-103`; `src/stub/stub.puck` (`map_node`); `src/stub/host.puck:237-254`; `src/node/scheduler.puck:710-722,805`; `src/node/refusals.puck` (`said`)
- Reasoning: What stands: no `Plan.Validate` exists, and the revised text still names it. A cut budget section with the old lengths gives `PLN99` where a cut in the sim or present section gives `PLN01` (lines 234-236), against §7. The stub skips the word at offset 28. What falls: sentinel ordinals are checked. For each import `paired` in the stub requires `code == 0xFFFFFFFF and ordinal == 0`, and the same for platform and split, before any native code is mapped (the web launcher does not run `paired`). The codes `PLN01` and `PLN99` share one player message, and plans are fetched by digest, so a cut one is refused earlier. The audit overlooked that the full reader never sees a node plan: `Plans.open` has one caller, which takes world plans alone, so for node plans the stub's subset is all there is.
- Recommendation: No conformance matrix. Remove `Plan.Validate` from the text and say who checks what: node for world plans, stub for node plans. Make line 236 return `plan_cut` when fewer bytes follow than the lengths say, and `plan_rest` only for more. Then drop the node branches of `Plans.open`, or have the producer run it on node plans.

## Totals

| Verdict | Count | IDs |
|---|---|---|
| upheld | 3 | W06, W07, W11 |
| partially upheld | 5 | W09, W10, W12, W13, W14 |
| overturned | 0 | |
| duplicate | 0 | |
| unresolved | 0 | |

Severity: all eight lowered to Low (W10 from High, the others from Medium). None raised.

## Notes for the consolidator

- W10 should leave the list of open design decisions: the original text already separates a failed `migrate` (refuses the joint edit) from a failed first tick (rolls back one world). It needs one clarifying sentence.
- W13 rests on a missed caller. Any other finding that says "no consumer was found" deserves a search for callers of the function that it cites.
- W09 and W14 share a pattern: a strict checker exists and no production path uses it (`LayoutWriter.check`, the node-plan branches of `Plans.open`). One decision, whether to use or delete them, settles both.
- W11 is the only finding here with a small code fix that is worth making whatever the text says.
- The revised text of `plan.md` §1 (body digest) and §2 (`Plan.Validate`, target 1 only) keeps the original faults. I saw no regression in the revised §§2-7 of `plan.md` or §§4-6 of `layout.md`, which I read for these findings and not as a full review of the edit.
- Not checked: no plan was built or launched, so the stub's refusal of 65 pools, the node's `NOD02`, the message of a deep state at a recompose and the course of a failed joint edit are from reading the code.
