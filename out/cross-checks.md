# Independent checks and reconciliation

[Inventory](inventory.md) · [Decision report](discrepancies.md) · [Section coverage](sections.md)

Each high-priority entry below received a second source reading. For the release and job findings, the language reviewer checked the first review. For the language, world and platform findings, the integrating reviewer followed the callers and consumers independently. The two data-route reviews also overlapped. A second reading of a possible race verifies the premise and limits of the question. It cannot establish an observed failure.

Source paths below omit the leading `src/` unless they name a case. The linked findings give the specification locations, alternatives and consequences.

## Checkpoint, data and replay

| Decision | Independent check and limit |
|---|---|
| [R1](discrepancies.md#r1) | Traced the old digest captured before rotation at `stub/saves.puck:339–349` through `finish` and `delete_files` to `stub/cas.puck:771–773`. A durable round can produce `.kept` before both index copies are durable. Linux `.later` queues work and `begin_sync` starts writeback (`stub/linux/os.puck:213,222`). Windows normally flushes each file. A valid round can repair the index. |
| [R2](discrepancies.md#r2) | An uncertain rename retains both saves. The question is the acknowledgement and final error. `stub/cas.puck:86–103` stores text, `stub/saves.puck:240,276–284,392–395` loses the distinction for the caller, and `node/scheduler.puck:4098–4105,4208–4225` can skip a tick already marked saved. No failed write was induced. |
| [W25](discrepancies.md#w25) | Checked the transient retry, one-time agreement and activation in `node/scheduler.puck:2690–2732,3045–3052,3215–3217,3486–3530,4310–4375,4567–4574`. No assignment clears `agreed`. The example needs an uncounted live boot, a delayed standalone world without children and no pending switch. Waking a sleeping world uses a separate rule. |
| [W04 / L1](discrepancies.md#w04) | Followed `puckc/running.puck:1141–1185`, `stub/stub.puck:423–479`, `stub/replays.puck:54–135`, `node/inputs.puck:52–59,177–185` and `node/scheduler.puck:1530–1582,1933–1942,2081–2082`. The preflight lists do not establish availability of every routed object. The recorded digest can survive in state even when the boot table cannot supply the bytes. |
| [W26](discrepancies.md#w26) | Checked the only call of `Inputs.recorded` at `node/scheduler.puck:3564–3568`, its range in `node/inputs.puck:292–321`, the skipped header in `stub/replays.puck:123–134` and the reconstructed tick at scheduler lines 1933–1942 and 1969–1971. The lists still undergo validation. This finding concerns original sequence numbers and flag classification. |
| [W05](discrepancies.md#w05) | Compared the question loop in `node/inputs.puck:103–118` with the adjacent ordered lists. `node/plans.puck:768–774,1041–1058` permits successive higher numbers for an occupied immediate row. Use two numbers in ascending order. Equal numbers can receive different handling. |
| [W08](discrepancies.md#w08) | Recomputed the alignment gap for one slot in `std/contracts/measures.puck:118–143` and compared coverage and validation in `std/contracts/layouts.puck:132–134,638–648,687–711`. Bytes 12 through 15 are outside generation and number fields. Outer integrity and state hash checks still apply. |
| [W10](discrepancies.md#w10) | Compared coordinated migration in `node/scheduler.puck:2461–2502` with per-world completion or rollback at 2147–2166, 2291–2333 and 3164–3175. The end of the transaction remains ambiguous. |
| [W15](discrepancies.md#w15) | Followed flag parsing (`stub/stub.puck:111–149`), front selection and the receive and send paths (`node/scheduler.puck:1934–1949,2147–2185,2826–2857`). Both native `os/{linux,win}/datagramsockets.puck` send paths can open a socket. No packets were transmitted for this review. |
| [W16](discrepancies.md#w16) | Searched the checkout for the lease tag and its consumers. `channel/papers.puck:150–172` checks body form for signing. Local recovery at `node/scheduler.puck:3540–3592` is checkpoint-based. No repository receiver validating continuity was identified. External validation remains possible. |
| [P22](discrepancies.md#p22) | Read both saving callbacks, ownership fallback and transaction creation in `stub/web/page.js:35–77,406–419,575–579` and notification batching in `stub/web/system.js:57–77`. A turn, transaction submission and durable completion are distinct events. No browser storage experiment. |

## Binary layout, ownership and concurrency

| Decision | Independent check and limit |
|---|---|
| [P31](discrepancies.md#p31) | Recomputed every field using `compiler/checker/types.puck:581–602` and `std/contracts/measures.puck:85–95`. Four 32-bit fields, an eight-byte sequence and two digests occupy 88 bytes. `worlds` ends at 92. `std/contracts/boots.puck:20–37` puts given, zero, flags, ticks and frames at 92, 96, 100, 104 and 112. `stub/stub.puck:425–440` and `node/scheduler.puck:274–277,1533,4614` use that same type. A size check alone cannot distinguish two 120-byte layouts. |
| [P05](discrepancies.md#p05) | Confirmed 256 slots and 100,000 attempts at `stub/host.puck:262–304`. The loop can exit without a recorded owner when every insertion fails. Ordinary queue saturation was not demonstrated. |
| [P06](discrepancies.md#p06) | `stub/map.puck:214–225` discards the result of `Os.remove_unwind` before returning storage. The Windows wrapper in `stub/win/os.puck:539` reports an outcome. This is a missing failure contract. |
| [P34](discrepancies.md#p34) | Checked `stub/gates.puck:26–71`, `stub/host.puck:420–434`, `stub/stub.puck:510–524` and `node/scheduler.puck:3883`. A future takeover needs a rule for callbacks arriving after drain. The current node rejects takeover. This remains a hypothesis about the protocol. |
| [P35](discrepancies.md#p35) | `stub/host.puck:262–307,439–455` has more than one reclamation entry point. `stub/map.puck:40–54,214–225` manages handles by allocation address. The unresolved premise is whether a concurrent call can encounter address and slot reuse. No such schedule was observed. |
| [L8](discrepancies.md#l8) | Rechecked the general restriction against `cases/given-data.puck`, `compiler/checker/feeds.puck:99–144`, `compiler/worlds.puck:481–484`, `compiler/composer.puck:613` and `node/plans.puck:602–605,972–1012`. The textual contradiction is clear. Acceptance of a narrower element domain through every stage remains unverified. |
| [I1](discrepancies.md#i1) | Rechecked native connect, receive and retry budgeting in `std/net/httprequests.puck:55–70,91–105,196–205` and `std/net/http.puck:33–34,140–166,228,251–260`. The idle clamp runs once and waits between retries check remaining time. The native connect timeout and repeated reads give separate examples. Browser fetch takes a different path. |

## Numeric results and device effects

| Decision | Independent check and limit |
|---|---|
| [L13](discrepancies.md#l13) | `compiler/checker/examples.puck:241–249` admits the integer type, `compiler/drawn.puck:225–226,323–333,410–421` counts a scalar once and `compiler/workloads.puck:55–82` combines five 32-bit draws into one offset. This supplies at most 160 bits. The affected API is workload sampling, separate from simulation draws. |
| [P09](discrepancies.md#p09) | In `compiler/checker/sampling.puck:203–228` the tie check follows conversion. At raw difference −2⁶³ + 1 the small positive term is 2⁻⁶², too small for a binary32 addition to distinguish the result from −2. The negative start changes the selected direction. No simulation-state change is implied. |
| [P27](discrepancies.md#p27) | Read `compiler/shaders.puck:205–214` and decoded both 32-bit patterns independently. They are 2,147,483,520 and 4,294,967,040. Their gaps from the respective integer maxima are 127 and 255. The counterexamples use finite values. |
| [P28](discrepancies.md#p28) | Compared `compiler/steps.puck:231–234` and the verifier's operand rules with `compiler/selection.puck:3866–3876`, `forms.puck:736–738` and `probes.puck:232–292`. The ordinary probe generator supplies constant 64-bit selectors. The disagreement is at the PIR interface. |
| [P23](discrepancies.md#p23) | Compared `gpu/web/card.puck:211–245` with `gpu/vulkan/drawing.puck:602–637` and checked the per-pass metadata path through `compiler/checker/{snapshot_reads,checker,shading}.puck` and `compiler/composer.puck:993`. The consumer can read the producer's buffer without sampling the snapshot itself. No live GPU run. |
| [W20](discrepancies.md#w20) | `node/seats.puck:203–238` preserves entries for other worlds, and `std/input/inputrequests.puck:39–72` uses a single timestamp. The local example covers timeout after a single publication. Two different worlds publishing at different times expose the remaining question. |

## Other reconciliations

- [L7](discrepancies.md#l7) covers the population slot count. [W12](discrepancies.md#w12) covers the separate type, pool-list and plan limits. A valid slot count alone does not guarantee admission.
- [W06](discrepancies.md#w06) concerns the target identifier. [P23](discrepancies.md#p23) concerns the behavior of an accepted program. [L4](discrepancies.md#l4) and [P11](discrepancies.md#p11) likewise distinguish source counts from executor capacity.
- [W17](discrepancies.md#w17) concerns the worlds participating in the stop test. [D5](discrepancies.md#d5) concerns how a historical run is labeled. Neither changes the stored state hashes.
- [I4](discrepancies.md#i4) and [I7](discrepancies.md#i7) separate provider selection from retry limits. [C2](discrepancies.md#c2) and [C4](discrepancies.md#c4) separate handling interim responses from parsing object ranges.
- Rechecked early loop exits against `compiler/shares.puck:630–644`. Both extra counters and reductions are excluded. Confirmed nonblocking snapshot publication with `std/contracts/presentslots.puck:63–105` and player transfer with `compiler/worlds.puck:979–986` and `cases/refused/W017-6.puck`. These are clarifications, with no remaining dispute on those points.

- [P17](discrepancies.md#p17) was narrowed after checking `spec/plan.md` §§2 and 7 and `node/plans.puck:523–545`. Acyclic imports are already required. The unresolved point is capacity across browser image generations.
- [W09](discrepancies.md#w09) was checked again against `std/contracts/layouts.puck:163–176,665–675`, including the single zero byte. [W14](discrepancies.md#w14) was checked against the final-section length comparison at `node/plans.puck:233–236` and the skipped word at `stub/plan.puck:77`.
- [L11](discrepancies.md#l11) was checked against the whole-view, element type and lifetime conditions at `std/memory/memory.puck:13–25`. [I2](discrepancies.md#i2) was checked against the actual cache key fields and empty extra part at `std/net/credentials.puck:85–100,125`.
