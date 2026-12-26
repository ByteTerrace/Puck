# Specification decisions

Review of `3df08eb3359bc242fe224fc5ca2cb2050f404797` and the accompanying editorial changes. All 111 decisions are **open**. Recommendations leave the existing requirements in force pending a decision. See the [coverage inventory](inventory.md) for the source ledgers, second readings and verification limits. The [independent checks](cross-checks.md) cover every high-priority finding.

## Decisions to take first

1. **Save and resume.** Agree on one recovery instant across a delayed restore ([W25](#w25)), the durability required before deleting a checkpoint ([R1](#r1)) and what success means after a failed sync ([R2](#r2)). Define browser ownership and completion separately ([P22](#p22)).
2. **Determinism and authority.** Decide when data may change, what to do about an unavailable recorded object ([W04 / L1](#w04)), which raw records must be validated ([W26](#w26), [W08](#w08), [W05](#w05)), whether playback can send traffic ([W15](#w15)) and who verifies the lease chain ([W16](#w16)). Specify the commit point for a joint edit ([W10](#w10)).
3. **Binary and ownership boundaries.** Resolve the [version 6 boot offsets](#p31) before producing an independent reader. Define failure handling for retired mappings ([P05](#p05), [P06](#p06)), confirm the ownership assumptions in [P34](#p34) and [P35](#p35), then address input borrowing ([L8](#l8)) and accepted PIR counter types ([P28](#p28)).
4. **Visible differences and bounded work.** Set one rule for a missing snapshot ([P23](#p23)), interpolation ([P09](#p09)), shader saturation ([P27](#p27)) and per-world effect expiry ([W20](#w20)). Decide what a network time limit covers ([I1](#i1)) and how workloads sample wide integers ([L13](#l13)).

## Reading the report

| Severity | Confirmed | Ambiguous | Missing documentation | Suspected | Total |
|---|---:|---:|---:|---:|---:|
| High | 18 | 2 | 2 | 2 | 24 |
| Medium | 34 | 17 | 10 | 2 | 63 |
| Low | 12 | 4 | 5 | 3 | 24 |
| **Total** | 64 | 23 | 17 | 7 | 111 |

- **High** can affect recovery, determinism, resource ownership, external effects, binary interoperability or a materially wrong result. **Medium** can change which inputs work, published behavior or estimates. **Low** affects narrower cases, tooling or guidance. Severity estimates impact, not frequency.
- **Confirmed discrepancy** means a concrete disagreement in the published rules, supplied data or an identified code path. A finding at a format or API boundary need not be reachable from a typical source program. **Ambiguity** means the intended scope or precedence is unresolved. **Missing documentation** covers observable limits and unspecified failure behavior. A **suspected issue** needs further evidence.
- Each entry has one primary classification. [W04 / L1](#w04) combines two reviews of the same data route and counts once. The view exception in L8 is a confirmed textual conflict. Its narrower-type example is conditional. Other related entries require separate decisions.
- Paths are relative to the repository. Short source names inherit the preceding directory. Line numbers refer to unchanged code and fixtures. Section names refer to the edited pages. Examples are source traces or numerical counterexamples unless the inventory records execution.

## High-priority findings

- [R1](#r1) Reclamation can precede index durability · Confirmed discrepancy
- [R2](#r2) An uncertain save can be acknowledged · Confirmed discrepancy
- [I1](#i1) A job limit is not an end-to-end deadline · Confirmed discrepancy
- [W04 / L1](#w04) World data across runs and missing replay dependencies · Missing documentation
- [W05](#w05) Duplicate questions can pass replay validation · Confirmed discrepancy
- [W08](#w08) Restore accepts nonzero padding in a pool header · Confirmed discrepancy
- [W10](#w10) Joint edits can diverge after their first ticks · Ambiguity
- [W15](#w15) Replay can send datagrams · Confirmed discrepancy
- [W16](#w16) Who validates authority transfer? · Ambiguity
- [W20](#w20) One world's ticks can keep another world's haptics running · Confirmed discrepancy
- [W25](#w25) Late fallback can bypass coordinated rollback · Confirmed discrepancy
- [W26](#w26) Replay skips tick-number checks across a switch · Confirmed discrepancy
- [P05](#p05) Full retirement queue can lose a mapping · Confirmed discrepancy
- [P06](#p06) Unwind deregistration failure is ignored · Missing documentation
- [P09](#p09) A near tie in unit64 interpolation can take the opposite arc · Confirmed discrepancy
- [P22](#p22) Browser persistence does not enforce all published guarantees · Confirmed discrepancy
- [P23](#p23) A missing web snapshot can expose a previous kernel result · Confirmed discrepancy
- [P27](#p27) Shader integer saturation stops short of the maximum · Confirmed discrepancy
- [P28](#p28) The verifier accepts counter writes the back ends cannot honor · Confirmed discrepancy
- [P31](#p31) Version 6 Boot fields occupy different offsets · Confirmed discrepancy
- [P34](#p34) Callback registration while changing generations · Suspected issue
- [P35](#p35) Identity of a retired mapping during concurrent reclamation · Suspected issue
- [L8](#l8) Borrowed views at the world input boundary · Confirmed discrepancy
- [L13](#l13) A workload cannot sample the full integer range · Confirmed discrepancy

## Index by subject

- [Recovery, replay and authority](#recovery-replay-and-authority) · [W25](#w25), [W04 / L1](#w04), [W26](#w26), [W05](#w05), [W08](#w08), [W15](#w15), [W16](#w16), [W17](#w17), [W18](#w18), [W21](#w21), [R1](#r1), [R2](#r2), [P22](#p22), [P26](#p26)
- [Installation, publishing and transport](#installation-publishing-and-transport) · [R3](#r3), [R4](#r4), [C1](#c1), [C2](#c2), [C3](#c3), [C4](#c4)
- [Language, types and storage](#language-types-and-storage) · [L2](#l2), [L3](#l3), [L5](#l5), [L6](#l6), [L7](#l7), [L8](#l8), [L9](#l9), [L10](#l10), [L11](#l11), [L14](#l14), [L15](#l15)
- [Arithmetic, proofs and cost estimates](#arithmetic-proofs-and-cost-estimates) · [A1](#a1), [A2](#a2), [A3](#a3), [A4](#a4), [A5](#a5), [L12](#l12), [L13](#l13), [W01](#w01), [W02](#w02), [W03](#w03)
- [Composition, layout and migration](#composition-layout-and-migration) · [W06](#w06), [W07](#w07), [W09](#w09), [W10](#w10), [W11](#w11), [W12](#w12), [W13](#w13), [W14](#w14)
- [Device input and output](#device-input-and-output) · [W19](#w19), [W20](#w20), [W22](#w22), [W23](#w23), [W24](#w24), [P19](#p19), [P20](#p20), [P21](#p21)
- [Native interfaces, images and workers](#native-interfaces-images-and-workers) · [P31](#p31), [P01](#p01), [P02](#p02), [P03](#p03), [P04](#p04), [P05](#p05), [P06](#p06), [P32](#p32), [P33](#p33), [P34](#p34), [P35](#p35), [P36](#p36), [P37](#p37), [P38](#p38), [P39](#p39)
- [Compiler IR, shaders and display](#compiler-ir-shaders-and-display) · [P27](#p27), [P28](#p28), [P29](#p29), [P30](#p30), [L4](#l4), [P07](#p07), [P08](#p08), [P09](#p09), [P10](#p10), [P11](#p11), [P12](#p12), [P13](#p13), [P14](#p14), [P23](#p23)
- [Browser runtime](#browser-runtime) · [P15](#p15), [P16](#p16), [P17](#p17), [P18](#p18), [P24](#p24), [P25](#p25)
- [Credentials, jobs and cloud storage](#credentials-jobs-and-cloud-storage) · [I1](#i1), [I2](#i2), [I3](#i3), [I4](#i4), [I5](#i5), [I6](#i6), [I7](#i7)
- [JSON](#json) · [J1](#j1), [J2](#j2), [J3](#j3), [J4](#j4), [J5](#j5)
- [Guides, examples and reference data](#guides-examples-and-reference-data) · [D1](#d1), [D2](#d2), [D3](#d3), [D4](#d4), [D5](#d5), [D6](#d6), [D7](#d7)

## Recovery, replay and authority

<a id="w25"></a>

### W25 · Late fallback can bypass coordinated rollback

**High** · Confirmed discrepancy

[`spec/input.md`](../spec/input.md) §4 requires a world falling back to `older` at launch to bring later peers back one save. The separate wake rule for sleeping keyed worlds in §5 allows peers to retain their answers. For an ordinary live launch, [`src/node/scheduler.puck:3486–3530`](../src/node/scheduler.puck#L3486) allows a world to retry a transient failure for 15 seconds. `agree` at 4310–4338 skips a retrying world without children when `--ticks` is absent (see `has_started` at 3045–3052), considers only prepared worlds for rollback and sets `node.agreed` at 4373. The worker calls it only while that flag is false (4568). `starts_together` and `start_boot` at 2690–2732 can admit the late world after the others have ticked.

Suppose A and B saved together. A's latest checkpoint is temporarily busy. B starts. A's retry reveals damage, so A restores its previous save. The agreement check has already finished. B retains state that may depend on a transfer A no longer remembers. Recommend waiting for every participating world's restore outcome before allowing any live ticks, even if that delays startup by the retry interval. If prompt startup matters more, prohibit late fallback into a running group and explicitly defer that world until coordinated restart. This is distinct from loss of an index entry during a save. See [R1](#r1) and [R2](#r2) for the preceding save protocol.

<a id="w04"></a>
<a id="l1"></a>

### W04 / L1 · World data across runs and missing replay dependencies

**High** · Missing documentation

**Lifetime (L1, ambiguity).** [`spec/lang.md`](../spec/lang.md) §8, Data, promises the same bytes every tick. [`spec/input.md`](../spec/input.md) §2 allows a later change of digest. In [`src/puckc/running.puck:1141–1185`](../src/puckc/running.puck#L1141), a later invocation can change the configured map. [`src/node/scheduler.puck:1530–1543`](../src/node/scheduler.puck#L1530) compares current routes with saved state. A map's dimensions cached on an earlier tick can become stale after a resume with new bytes.

**Availability (W04, missing failure contract).** [`spec/input.md`](../spec/input.md) §§2–3 and [`spec/lang.md`](../spec/lang.md) “Data” require the same bytes for replay. [`spec/release.md`](../spec/release.md) §4 specifies the store's data file and replay checks but does not specify failure handling for unavailable recorded objects. [`src/stub/stub.puck:423–454,459–479`](../src/stub/stub.puck#L423) loads the current data list. [`src/node/scheduler.puck:1552–1582,1934–1943,2081–2082`](../src/node/scheduler.puck#L1552) opens only that table, applies recorded routes and supplies an empty view on a digest miss. [`src/node/inputs.puck:52–59,177–185`](../src/node/inputs.puck#L52) checks the index and copies the digest. The launch checks in [`src/stub/replays.puck:54–135`](../src/stub/replays.puck#L54) cover plan, recording and starting save, and skip the per-tick lists. Replay need not find the bytes even if the object exists in the store.

In [`cases/given-data.puck`](../cases/given-data.puck) a map containing `#..#` yields two walls. Remove its entry from the boot list before playback and the same route can yield zero walls. The chain still commits to the recorded digest, not what the tick read. For live changes, pin data for the world’s lifetime or define immutability per digest with explicit routing boundaries. Pinning simplifies caching but prevents in-place updates. Recommend the per-digest rule. For playback, recommend resolving every nonzero digest by content and refusing replay or resume before an affected tick if unresolved. That may require retaining older objects. Alternatively require explicit external provisioning and reject any mismatch. Either choice should distinguish absent data (zero route) from missing required objects. See [L8](#l8) for the lifetime of an individual view and [P26](#p26) for browser file selection.

<a id="w26"></a>

### W26 · Replay skips tick-number checks across a switch

**High** · Confirmed discrepancy

[`spec/input.md`](../spec/input.md) §§2–3 require contiguous tick numbers starting at 1 and the expected nonzero successor (`INP11`), including when switches are supplied separately ([`spec/release.md`](../spec/release.md) §4). [`src/stub/replays.puck:73–88,121–135`](../src/stub/replays.puck#L73) walks the recording but skips each eight-byte tick number. [`src/node/inputs.puck:292–315`](../src/node/inputs.puck#L292) checks a range. Its only caller, [`src/node/scheduler.puck:3564–3568`](../src/node/scheduler.puck#L3564), excludes the prefix covered by the checkpoint and stops before the first scheduled switch. The switch paths at 2505–2519, 3416–3432 and 3637–3664 never check another range. At 1933–1941 and 1970 the scheduler writes the expected tick and copies only the lists. `Inputs.check` ([`src/node/inputs.puck:133–143`](../src/node/inputs.puck#L133)) therefore compares the reconstructed number. The stub also classifies any reserved flag bit as a switch (`INP21`) instead of a flags error (`INP02`).

Consider two structurally valid records numbered 1 and 9 with a compatible switch scheduled for tick 2. The first passes the initial check. The second supplies its lists to tick 2 and the chain commits to that reconstructed tick. An incorrect number in the skipped prefix before a checkpoint is also missed. Recommend checking the original sequence and reserved bits on the existing whole-recording walk, then checking payloads against the active plan at the point of use. Checking raw headers only immediately before each tick avoids startup work but leaves skipped records unchecked and can discover a malformed suffix after play begins. Include switched, resumed and no-switch cases.

<a id="w05"></a>

### W05 · Duplicate questions can pass replay validation

**High** · Confirmed discrepancy

[`spec/input.md`](../spec/input.md) §2 requires unique (function, asker) questions in decision order. [`src/node/inputs.puck:39–132,265–287,290–314`](../src/node/inputs.puck#L39) checks each question's indices and payload but never tracks previous pairs. The lists before and after it do check uniqueness. [`src/node/plans.puck:766–774,1041–1058`](../src/node/plans.puck#L766) can execute two successive numbers on the same occupied immediate row. [`src/node/scheduler.puck:1934–1973`](../src/node/scheduler.puck#L1934) feeds this validator on playback.

For a two-row immediate export, two valid questions for row 0 numbered 8 and 9 fit the space for two distinct rows. A state-changing answer can run twice in a tick. Equal-number replays may suppress the second call but still accept noncanonical bytes. Recommend tracking seen rows across all functions while preserving decision order. This costs bounded scratch space. Permitting repeated rows would require redefining answer retention, ordering and the input budget.

<a id="w08"></a>

### W08 · Restore accepts nonzero padding in a pool header

**High** · Confirmed discrepancy

[`spec/layout.md`](../spec/layout.md) §§3, 7–8 require zero padding throughout state. For a one-slot pool, [`src/std/contracts/measures.puck:118–143`](../src/std/contracts/measures.puck#L118) places occupancy at 0–7, generation at 8–11 and the pool number at 16–23. Bytes 12–15 are padding. [`src/std/contracts/layouts.puck:132–134,638–648,687–711`](../src/std/contracts/layouts.puck#L132) advances its covered range across the entire header. The specific pool checks cover live bits, generations and child numbering, leaving that gap unchecked. [`src/node/scheduler.puck:3690–3702,3718–3733`](../src/node/scheduler.puck#L3690) delegates each block's value validation to this code.

A nonzero byte at offset 12 can pass the layout check while changing the fingerprint. The outer SHA-256 and saved state fingerprint still have to match, so this is a canonicality gap, not evidence of undetected storage damage. Recommend checking the generation-to-number padding explicitly. Defining those bytes as unconstrained would weaken identical-state hashing.

<a id="w15"></a>

### W15 · Replay can send datagrams

**High** · Confirmed discrepancy

[`spec/input.md`](../spec/input.md) §9 promises that replay sends and needs no datagrams. [`src/stub/stub.puck:111–149,234,286–298,438`](../src/stub/stub.puck#L111) accepts `--play` and `--network` together and passes the flags on. [`src/node/scheduler.puck:1934–1949`](../src/node/scheduler.puck#L1934) skips network receipt during replay. But an uncounted replay with no live standalone world can be in front (2826–2857). A successful tick then calls `stage_of`, which checks the network flag and export size but never the recording (2147–2185). The native send paths open and use a socket ([`src/os/linux/datagramsockets.puck:42–63`](../src/os/linux/datagramsockets.puck#L42) and [`src/os/win/datagramsockets.puck:52–73`](../src/os/win/datagramsockets.puck#L52)).

For example, replaying a recorded request in [`cases/seat-with-arrays.puck:9–17,32–38`](../cases/seat-with-arrays.puck#L9) can send another reply to a live peer on the same machine. Recording input isolates simulation from new traffic but currently permits repeating an external effect. Recommend suppressing sends and port binding for replay worlds, with tests for mixed live/replay launches. Rejecting the combination of flags is simpler but disables networking for the live worlds too.

<a id="w16"></a>

### W16 · Who validates authority transfer?

**High** · Ambiguity

[`spec/input.md`](../spec/input.md) §4 requires the owner to sign epoch 0 for tick 1 with two zero digests. For each later epoch the previous holder must sign for the next tick, last checkpoint and previous lease. [`src/channel/channel.puck:38,82,215–244`](../src/channel/channel.puck#L38) accepts a key and body. [`src/channel/papers.puck:150–172`](../src/channel/papers.puck#L150) checks tag and size, then appends the signer and signature. There is no owner, previous lease or checkpoint input for checking continuity. A repository search for the tag, lease references and signer calls found no lease consumer. Local restore takes the epoch and chain from a checkpoint ([`src/node/scheduler.puck:3538–3592`](../src/node/scheduler.puck#L3538)), as §4 expressly allows.

For example, the signer accepts a well-sized epoch-0 body beginning at tick 2. Successful signing alone does not establish who may advance the world. This is a protocol boundary question, with no evidence that local resume accepts such a lease. Recommend specifying where the chain is validated and how a receiver rejects conflicting handoffs before claiming support for authority transfer. An external verifier keeps the local launcher simple but needs a defined interface. A repository verifier can share fixtures with the signer but needs trusted owner and predecessor data. See [R4](#r4) for the separate question of which historical plans remain available.

<a id="w17"></a>

### W17 · Which worlds count toward a fixed run?

**Medium** · Confirmed discrepancy

[`spec/input.md`](../spec/input.md) §5 says the first world to reach the count ends a fixed run after that instant. [`src/node/scheduler.puck:959–961,3165–3180`](../src/node/scheduler.puck#L959) tests the ticks since resume and excludes `is_started()` worlds. A nonzero maker denotes a started world ([`src/std/contracts/identities.puck:125`](../src/std/contracts/identities.puck#L125)) unless playing a recording. This excludes live worlds started through both `new` and keyed questions.

A 60 Hz parent can start a 120 Hz child with a long-running script. The child may complete 100 ticks before the parent does, yet the run continues. The stopping rule changes which states benchmarks compare. Recommend counting standalone worlds and replays only, so dynamic spawning cannot shorten a measurement. Counting all worlds instead matches the current wording but makes the stopping instant depend on spawn timing. Either way, specify the baseline after resume.

<a id="w18"></a>

### W18 · Counted runs admit custom seats

**Medium** · Confirmed discrepancy

[`spec/input.md`](../spec/input.md) §7 reserves other seat types for recordings (`NOD03`). [`src/node/seats.puck:28–36`](../src/node/seats.puck#L28) checks supported device layouts, but its only caller at [`src/node/scheduler.puck:735–739`](../src/node/scheduler.puck#L735) skips this check for nonzero `--ticks` even without a recording (277). The diagnostic ([`src/node/refusals.puck:78`](../src/node/refusals.puck#L78)) mentions only playback.

A plan like [`cases/written-zeros.puck`](../cases/written-zeros.puck) uses a custom `Stick` seat. It can pass this check in a counted run and fail in ordinary play. Passing a fixed run therefore does not establish live device compatibility. Recommend deciding whether headless counted runs intentionally support synthetic zero input and stating that distinction in both the reference and diagnostic. Enforcing the same seat checks everywhere makes counted runs more representative but limits custom-seat trials.

<a id="w21"></a>

### W21 · Socket ownership when the front world changes

**Medium** · Ambiguity

[`spec/input.md`](../spec/input.md) §9 grants networking to the front world and describes delivery since its previous tick. [`src/node/stages.puck:27–29`](../src/node/stages.puck#L27) keeps one socket per node. [`src/node/scheduler.puck:1301,1946–1949,2159,2182–2185`](../src/node/scheduler.puck#L1301) changes the front world, reads before its tick and reconfigures the socket only on a later send with an export. The native implementations ([`src/os/linux/datagramsockets.puck:20–47,66–89`](../src/os/linux/datagramsockets.puck#L20) and [`src/os/win/datagramsockets.puck:27–58,76–106`](../src/os/win/datagramsockets.puck#L27)) retain the socket until port or scope changes. A zero port or failed bind suppresses output as well as receipt. Counted runs skip the entire send path.

A new front world with a datagram seat can receive queued traffic for the previous world's port before requesting its own. If it has no export, the old socket can remain open. Recommend defining ownership across focus, transfer, plan change and loss of the export, closing or detaching the socket before a different world's first receive. This can drop pending replies. A shared endpoint preserves them but needs an explicit delivery and filtering contract. Also specify the behavior of zero or unavailable ports and counted runs.

<a id="r1"></a>

### R1 · Reclamation can precede index durability

**High** · Confirmed discrepancy

**Contract.** [`spec/release.md`](../spec/release.md) §4, Installed worlds and replays, permits deletion only after two successors and a synced index no longer referring to the save.

**Trace.** [`src/stub/installs.puck:378–389,492–500`](../src/stub/installs.puck#L378) returns `.kept` after a durable round even if an entry write fails. Successful index writes request `.later`. Linux defers sync until settlement ([`src/stub/cas.puck:573,618–631`](../src/stub/cas.puck#L573)). [`src/stub/saves.puck:267–283,392–394,475–495`](../src/stub/saves.puck#L267) settles before placing this round, then treats `.kept` as sufficient for deletion. There is no intervening index sync. For checkpoints A, B, C, committing C may delete A while the durable index still names B and A. A valid round can repair the index. If that round is subsequently unreadable or damaged, a fallback can be missing. This is an ordering mismatch. The trace does not establish actual data loss.

**Decision.** Defer reclamation to the next successful index settlement (more temporary space), sync each index before deletion (more I/O), or explicitly allow a durable round to substitute for the synced index (weaker recovery after damage). Recommend deferred reclamation, including a final settlement on exit. Verify with an interrupted save and a failed second index write.

<a id="r2"></a>

### R2 · An uncertain save can be acknowledged

**High** · Confirmed discrepancy

**Contract.** [`spec/release.md`](../spec/release.md) §4 requires both saves to survive uncertainty, a warning on failure and REL23 for a final index failure. The meaning of success after an uncertain rename needs a decision.

**Trace.** A failed sync after a visible rename returns `.unsure` at [`src/stub/installs.puck:376–380`](../src/stub/installs.puck#L376). [`src/stub/saves.puck:276–284,392–395`](../src/stub/saves.puck#L276) skips deletion but sets each pending result to `.kept`. Line 240 ignores the final recovery result. [`src/node/scheduler.puck:4208–4225`](../src/node/scheduler.puck#L4208) advances the checkpoint and saved tick on that answer. If the rename is visible but sync and subsequent recovery both fail, the caller can report a saved tick without establishing durability.

**Decision.** Preserve both candidates and surface a pending result until recovery establishes durability, or retry synchronously before acknowledging (longer shutdown). Recommend an explicit pending state with a bounded final retry and REL23 on unresolved shutdown. This is distinct from R1 even if no file is deleted.

<a id="p22"></a>

### P22 · Browser persistence does not enforce all published guarantees

**High** · Confirmed discrepancy

**Contract and observation.** [`spec/web.md`](../spec/web.md) §11 promises one saving page, excludes running and log.txt, and describes one transaction per turn with disk-like saves. [`src/stub/web/page.js:35–70`](../src/stub/web/page.js#L35) sets mine true if navigator.locks is absent and submits relaxed IndexedDB transactions without waiting for completion. Lines 406–419 exclude both transient files for direct play. The author callback at 575–579 uses two transactions and excludes only running from store changes. [`src/stub/web/system.js:57–77`](../src/stub/web/system.js#L57) batches notifications asynchronously. Two pages without Web Locks but with IndexedDB can both believe they own persistence.

**Consequence and choice.** Concurrent writers can overwrite each other's saves. A completed in-memory write does not establish durable browser storage, and compiler and store writes can complete independently. Require the lock or an alternate exclusive lease before enabling persistence and define the transaction and acknowledgement boundary, or make storage best-effort and disclose weaker guarantees. Recommend read-only fallback without ownership, one shared transient-file filter and an explicit per-save completion signal. See [W24](#w24) for the separate delivery of page lifecycle events.

<a id="p26"></a>

### P26 · Partial and empty player data

**Low** · Ambiguity

**Contract and observation.** [`spec/web.md`](../spec/web.md) §9 describes prompting when a world has no data. [`src/stub/web/page.js:461–468,486–508,597–605`](../src/stub/web/page.js#L461) asks automatically only if every remaining input lacks a digest. A previously supplied file can suppress the prompt for a second missing name. A zero-byte file gives an empty digest and no stored object.

**Consequence and choice.** A player may need the Data action to supply a missing input and cannot distinguish an empty file from absence. Prompt per missing required name and hash empty files, or define the present all-empty behavior and let worlds handle absence. Recommend defining empty versus absent consistently with the release data contract before changing prompts. See [W04 and L1](#w04) for the separate replay dependency.

[Back to index](#index-by-subject)

## Installation, publishing and transport

<a id="r3"></a>

### R3 · The selector has its own program limit

**Medium** · Missing documentation

**Contract and behavior.** [`spec/release.md`](../spec/release.md) §§2, 4–5 discusses pinning and staging. [`spec/channel.md`](../spec/channel.md) §4 describes general objects. [`src/selector/selector.puck:27–54,179,309`](../src/selector/selector.puck#L27) caps program reads and downloads at 268,435,456 bytes. [`src/stub/heads.puck:119–132`](../src/stub/heads.puck#L119) uses the declared object size. A 257 MiB stub fits the channel but cannot be installed by this selector. A release may therefore be distributable without being launchable.

**Decision.** Adopt the selector cap across publishing and staging, or raise it with an explicit memory budget. Recommend agreeing on a program cap and checking it at release creation, before upload.

<a id="r4"></a>

### R4 · Scope of the plan closure

**Medium** · Ambiguity

**Contract and behavior.** [`spec/release.md`](../spec/release.md) §§1 and 5 call for the transitive closure. §4 separately requires retention of later plans via `before`. [`src/channel/channel.puck:354–401,445–463`](../src/channel/channel.puck#L354) enumerates current images, layouts, question/answer schemas, frame and shader dependencies. It does not walk the plan's predecessor chain. [`src/channel/serving.puck:555–568`](../src/channel/serving.puck#L555) and [`src/stub/heads.puck:119–132`](../src/stub/heads.puck#L119) check listed objects. For a plan C following B following A, a new manifest need not list B. An installer copying that manifest's products alone cannot assume it can migrate an A save.

**Decision.** Define closure for direct launch separately from historical migration availability (compact manifests, retained history required), or require all migration ancestors in each release (larger manifests). Recommend separate definitions and a publication check for required history. Cross-check with [`spec/plan.md`](../spec/plan.md) §6.

<a id="c1"></a>

### C1 · Maximum object upload differs by one byte

**Medium** · Confirmed discrepancy

**Contract and behavior.** [`spec/channel.md`](../spec/channel.md) §§1 and 4 allow 4 GiB by default, one byte above the stub. Both [`src/channel/serving.puck:23,414–420`](../src/channel/serving.puck#L23) and [`src/stub/channeldownloads.puck:244–252`](../src/stub/channeldownloads.puck#L244) cap objects at 0xFFFFFFFF. A declared 4,294,967,296-byte upload gets 413 before the body. A client using the published maximum cannot upload it.

**Decision.** Align the text to 2³² − 1, or extend both transfer paths and downstream size checks. Recommend the common existing limit, with boundary cases at and above it.

<a id="c2"></a>

### C2 · The stub limits interim responses

**Low** · Confirmed discrepancy

[`spec/channel.md`](../spec/channel.md) §1 says the stub skips 1xx responses. [`src/std/net/httpmessages.puck:289–295,495–496`](../src/std/net/httpmessages.puck#L289) excludes 101 and bounds interim replies at eight. [`src/stub/channeldownloads.puck:158,181–210`](../src/stub/channeldownloads.puck#L158) uses both decisions. A ninth 103 can prevent the client from reaching the final 200. Recommend specifying the cap and treatment of 101. An alternative would allow additional interim responses up to a time or byte budget, complicating client resource accounting.

<a id="c3"></a>

### C3 · Size validation differs by publication type

**Medium** · Ambiguity

**Contract and behavior.** [`spec/channel.md`](../spec/channel.md) §§3 and 5 distinguish missing products (409) and invalid records (422). The latter section leaves size validation implicit. [`src/channel/serving.puck:555–561,578–600`](../src/channel/serving.puck#L555) calls `wrong_size` for heads alone. [`src/stub/release.puck:276–283`](../src/stub/release.puck#L276) checks only the numeric form. A validly signed association with a 99-byte image listed as 100 bytes may be stored permanently. Consumers cannot assume the server has checked the size.

**Decision.** Require the same size check for both endpoints or explicitly put it on consumers alone. Recommend checking at publication too because associations are immutable.

<a id="c4"></a>

### C4 · Long range endpoints disable clipping

**Low** · Confirmed discrepancy

[`spec/channel.md`](../spec/channel.md) §4 promises clipping of an oversized range end. [`src/channel/serving.puck:340–351,380–402`](../src/channel/serving.puck#L340) ignores a range with more than 18 digits in either endpoint. For a 100-byte object, `bytes=90-1000000000000000000` yields the whole 200 response instead of a clipped 206. Clients may process or buffer unexpected bytes. Specify the digit bound and full-response fallback, or saturate valid oversized endpoint values during parsing. Recommend saturation to preserve clipping without requiring arbitrary-precision arithmetic.

[Back to index](#index-by-subject)

## Language, types and storage

<a id="l2"></a>

### L2 · Introductory syntax conflicts with language rules

**Medium** · Confirmed discrepancy

**Conflict and evidence.** Three entries in [`spec/syntax.md`](../spec/syntax.md) disagree with [`spec/lang.md`](../spec/lang.md) and the compiler.

- The types row calls `'a'` a `u8`. `lang.md` §1 calls it a bare integer. [`src/compiler/words.puck`](../src/compiler/words.puck), `letter_worth`, emits digits and [`src/compiler/checker/expressions.puck`](../src/compiler/checker/expressions.puck), `literal`, passes kind `.none`. ASCII limits the literal's value, not its integer type.
- The Boolean row shows `a and b or not c`. `lang.md` §4, Operators and loops, and [`src/compiler/grammar.puck`](../src/compiler/grammar.puck), `note_unclear` and `tell_unclear`, require parentheses. [`cases/refused/S010-1.puck`](../cases/refused/S010-1.puck) expects the diagnostic for this mix.
- The storage note rules out copying objects with arrays. `lang.md` §6 distinguishes whole assignment from returning such a value. [`src/compiler/checker/copies.puck`](../src/compiler/checker/copies.puck), `whole`, calls `Bulk.copy` after checking type, embedded views and population restrictions. Passing a struct by address, as in [`cases/arrays-by-value.puck`](../cases/arrays-by-value.puck), is a different operation.

**Consequence.** A reader may predict the wrong inferred width, copy an expression the parser rejects, or avoid a valid assignment.

**Decision.** I recommend aligning the guide with the detailed rules, using `u8('a')` for an explicitly typed value, `(a and b) or not c` and an explanation of assignment versus argument passing. Adopting the guide's semantics would require changing literal inference, parser diagnostics and bulk assignment behavior, with effects on existing programs.

<a id="l3"></a>

### L3 · Arrays inside seat records

**Medium** · Ambiguity

**Conflict.** [`spec/lang.md`](../spec/lang.md) §3 says to use an array-free record for a single seat. Readers could take this as a restriction on all seat types. [`spec/input.md`](../spec/input.md) §7 explicitly accepts `Datagrams.Batch`. [`src/compiler/worlds.puck`](../src/compiler/worlds.puck), `is_seat`, calls [`src/compiler/interfaces.puck`](../src/compiler/interfaces.puck), `is_given`, which admits array storage. [`cases/seat-with-arrays.puck`](../cases/seat-with-arrays.puck) declares exactly this seat and reads the first byte of its first datagram.

**Consequence.** Applying the apparent restriction to every seat would exclude an existing network input type. Assuming all structurally valid records can be populated by a live device would also conflict with `input.md`.

**Decision.** Recommend stating which layouts a seat may carry separately from the named types a live device supplies. If array-free is a design requirement for custom seats, make the exceptions explicit and enforce them. The latter introduces separate rules for built-in inputs.

<a id="l5"></a>

### L5 · Recursion through a function table

**Low** · Missing documentation

**Boundary.** [`spec/lang.md`](../spec/lang.md) §4 describes a 65,536-call depth limit and the maximum of compatible formulas for table entries. [`src/compiler/checker/dispatches.puck`](../src/compiler/checker/dispatches.puck) constructs the selector and [`src/compiler/checker/recursion.puck`](../src/compiler/checker/recursion.puck), `hold` and `deepest` (169–217), double the maximum for a recursive component containing a selector. [`cases/recursive-choice.puck`](../cases/recursive-choice.puck) and [`cases/tables-of-functions.puck`](../cases/tables-of-functions.puck) illustrate the individual mechanisms.

**Example and consequence.** A decreasing formula with maximum 32,769 that goes through such a selector can exceed the checker’s 65,536 limit despite the source depth fitting it. The checker emits `E017`, which can surprise someone refactoring direct recursion into a table.

**Decision.** Recommend identifying this as a checker resource limit with an example. Defining it as a permanent language rule would tie implementations to the current dispatch strategy. An alternative is to remove the extra active frame before enforcing the source limit.

<a id="l6"></a>

### L6 · When view equality needs the library

**Low** · Confirmed discrepancy

**Rule and implementation.** In [`spec/lang.md`](../spec/lang.md), Built-ins, view comparison requires `Views.equal` for variable lengths or more than 32 bytes. [`src/compiler/checker/places.puck`](../src/compiler/checker/places.puck) (49–55) marks fixed lengths. [`src/compiler/checker/alike.puck`](../src/compiler/checker/alike.puck), `same` and `shows` (31–34, 98–137, 186–206), can compare known lengths inline up to 128 bytes when either operand is fixed-size, or up to 32 otherwise. A known length on just one side can suffice, since the generated code checks lengths before reading. The implementation link was corrected to the file that controls the thresholds.

**Example and consequence.** Two `[u8; 64]` parameters can take the inline path. The stated rule mispredicts dependencies and generated code for standalone modules.

**Decision.** Recommend documenting length and content equality separately from the current lowering thresholds. Making 32 bytes mandatory would simplify the rule but change code generation and library dependencies.

<a id="l7"></a>

### L7 · Population capacity differs by a factor of eight

**Medium** · Confirmed discrepancy

**Rule and implementation.** [`spec/lang.md`](../spec/lang.md), Populations, caps capacity at 131,072. [`src/compiler/checker/expressions.puck`](../src/compiler/checker/expressions.puck) (874, 960), `checker/types.puck` (541) and `checker/peopled.puck` (212–214) all use `Measures.most_slots`. [`src/std/contracts/measures.puck`](../src/std/contracts/measures.puck) (13, 135–143) defines it as 2²⁰, or 1,048,576, and sizes the pool subject to aggregate layout limits. [`src/std/contracts/layouts.puck`](../src/std/contracts/layouts.puck) and the allocation logic in [`src/std/collections/populations.puck`](../src/std/collections/populations.puck) use that representation. [`spec/layout.md`](../spec/layout.md), Pools, handles, generations, describes the resulting storage.

**Example and consequence.** A state population of 131,073 small records is over the published cap but below the checker and layout slot limits. Whether the total allocation fits the world's budget or a test's stack is a separate check. A tool that uses the published cap could reject a layout produced by the compiler.

**Decision.** Recommend agreeing on one language limit shared with the layout library and documenting size and budget checks separately. Keeping the smaller source limit would require explicit enforcement and a decision about loading larger existing layouts.

<a id="l8"></a>

### L8 · Borrowed views at the world input boundary

**High** · Confirmed discrepancy

**Rules.** [`spec/lang.md`](../spec/lang.md), Proofs and lifetimes, excludes views from inputs. Data explicitly binds `[u8]` and Ports describes read-only views for sampled arrays. [`cases/given-data.puck`](../cases/given-data.puck) reads a byte input and temporarily stores it in a struct. This conflict with the general exclusion is confirmed.

**Implementation.** [`src/compiler/checker/feeds.puck`](../src/compiler/checker/feeds.puck) (99–144) handles the optional array and byte view paths separately. The latter checks for a plain one-byte, read-only, unsized element representation. [`src/compiler/worlds.puck`](../src/compiler/worlds.puck), `is_data`, checks for a view. [`src/compiler/composer.puck`](../src/compiler/composer.puck), `data`, records key and offset. [`src/node/plans.puck`](../src/node/plans.puck) (602–605, 972–976, 1004–1012) and [`src/node/scheduler.puck`](../src/node/scheduler.puck) (1572–1582) expose an address and byte length. These paths do not appear to validate a narrower per-element domain.

**Example and consequence.** The guide both excludes and demonstrates `input map: [u8]`. It also leaves unclear whether other one-byte domains are eligible. If a narrower domain survived all preceding checks, arbitrary file bytes would not necessarily satisfy it. Acceptance of such a declaration through every stage remains unverified.

**Decision.** Recommend explicitly listing borrowed, read-only input exceptions, their lifetimes and the permitted element type. Require plain unrestricted `u8` for external files, or specify decoding and validation for each other supported domain. Restricting the type is simpler. Accepting further types needs defined failure semantics.

<a id="l9"></a>

### L9 · Upper limit on waits

**Low** · Missing documentation

**Boundary.** [`spec/lang.md`](../spec/lang.md), Scripts, requires at least one tick and specifies rounding. [`src/compiler/checker/statements.puck`](../src/compiler/checker/statements.puck), `lasting` (3351–3397), requires a `u32` tick count and checks that the rounded upper bound of a seconds expression also fits that type. [`src/compiler/checker/tell_ranges.puck`](../src/compiler/checker/tell_ranges.puck) (169–198) diagnoses values beyond 4,294,967,295 ticks. `until` durations use the same calculation.

**Example and consequence.** A wait of 4,294,967,296 ticks exceeds the checker limit even though its saved deadline is a `u64`. Authors may need to split a wait or narrow its argument range.

**Decision.** Recommend specifying the checker limit separately from the deadline representation. Supporting longer waits would require revisiting `ticks_left`, saved progress and display sampling.

<a id="l10"></a>

### L10 · Effects of pause across targets

**Low** · Ambiguity

**Conflict.** [`spec/lang.md`](../spec/lang.md), Memory and processors, describes `pause()` as passing time and giving the core to another thread. [`spec/pir.md`](../spec/pir.md), Steps not every processor has, distinguishes targets. [`src/compiler/selection.puck`](../src/compiler/selection.puck) (4146–4147) emits a processor pause. [`src/compiler/interpreter.puck`](../src/compiler/interpreter.puck) (1982–1985) and [`src/compiler/wasm_code.puck`](../src/compiler/wasm_code.puck) (772) treat it as a no-op. [`cases/pause.puck`](../cases/pause.puck) checks preservation of values and iterations.

**Consequence.** A wait loop cannot rely on `pause()` to yield execution to a particular thread or guarantee a delay across targets.

**Decision.** Recommend describing a processor hint with no timing or scheduling guarantee and cross-referencing the target differences. A guaranteed yield would require separate scheduler behavior and platform support.

<a id="l11"></a>

### L11 · Ownership on resize

**Medium** · Missing documentation

**Boundary.** [`spec/lang.md`](../spec/lang.md), Room from a source, specifies the same source, prefix preservation, zero fill, freeing on zero and failure leaving the old view intact. [`src/std/memory/memory.puck:13–25`](../src/std/memory/memory.puck#L13) also requires the entire view and the same element type. A successful resize can move the allocation, even on shrink. The source contract permits only the returned view after success. An empty old view requests a new allocation.

**Evidence and consequence.** [`src/std/memory/heaps.puck:615–644`](../src/std/memory/heaps.puck#L615) can copy the prefix to another block and free the old one. Crossing the large-allocation threshold can fail even on shrink. [`src/std/collections/growable.puck:62–84`](../src/std/collections/growable.puck#L62) passes the whole block and keeps the old view available on failure. Resizing just the first eight elements of a sixteen-element block would give the allocator an incorrect old size. Keeping a pointer to the original first element across a successful shrink could leave it referring to released storage.

**Decision.** Recommend documenting ownership and aliasing preconditions separately from recoverable allocation failures. Enforcing whole-allocation provenance in the checker or at run time would provide stronger diagnostics but requires tracking more than element type, address and length.

<a id="l14"></a>

### L14 · Exhaustive and sampled property counts

**Medium** · Confirmed discrepancy

**Rule and implementation.** [`spec/lang.md`](../spec/lang.md), Documentation, promises exhaustive testing through 400 inputs regardless of execution cost, an initial 400 draws otherwise, and `X004` when fewer than 32 can be made. [`src/compiler/tried.puck:38–62,664–695,733–749`](../src/compiler/tried.puck#L38) distinguishes complete enumeration from generated inputs. The scarcity error requires a failed attempt to generate an input on the sampled path. Without machine code, interpreter limits can cut even an enumerated run short. [`src/compiler/drawn.puck:450–465,1060–1084`](../src/compiler/drawn.puck#L450) adds known values to the initial 400 for a single scalar before generating other edge cases.

**Example and consequence.** [`cases/carries-side-by-side.puck:153`](../cases/carries-side-by-side.puck#L153) has only 3 × 3 × 2 = 18 inputs. Exhausting them is allowed. Authors can't infer the guaranteed test count or whether a small domain is an error from the published thresholds.

**Decision.** Recommend separating exhaustive coverage from the minimum number of successful draws and describing the step limit, native fallback and cutoff report explicitly. State whether 400 is a sample size or a total including known inputs. Strict counts would simplify reasoning about coverage but require a policy for very slow blocks and preserving small-domain tests.

<a id="l15"></a>

### L15 · Operator rule parameters have separate limits

**Low** · Confirmed discrepancy

**Rule and implementation.** [`spec/lang.md`](../spec/lang.md), Operator rewrite rules, says there is no limit beyond 64 terms per side and six commutative operators on the left. [`src/compiler/rules.puck:79–87`](../src/compiler/rules.puck#L79) reserves 11 letters for constants and 15 for other values. [`src/compiler/checker/rule_lines.puck:116–142`](../src/compiler/checker/rule_lines.puck#L116) assigns distinct letters from those sets for the entire block. Exhaustion produces `.too_many` in [`src/compiler/checker/tell_declared.puck:670–671`](../src/compiler/checker/tell_declared.puck#L670). See [`src/std/maths/operatorrules.puck`](../src/std/maths/operatorrules.puck) and [`cases/rules.puck`](../cases/rules.puck) for rule syntax.

**Example and consequence.** A block with 12 distinct constant parameters exceeds the encoding limit even when each rule fits the stated term and operator counts. Splitting those rules into separate blocks may be necessary.

**Decision.** Recommend documenting the parameter limits as current implementation constraints and distinguishing them from pattern depth. Removing the caps would require a different representation but would permit larger blocks.

[Back to index](#index-by-subject)

## Arithmetic, proofs and cost estimates

<a id="a1"></a>

### A1 · Least fixed-point rank

**Medium** · Confirmed discrepancy

[`spec/arithmetic.md`](../spec/arithmetic.md) §3 and [`spec/lang.md`](../spec/lang.md) §4 Built-ins say the least signed value ranks zero. Arithmetic §2 excludes the most negative fixed64 bit pattern. [`src/compiler/checker/ranks.puck:40–58`](../src/compiler/checker/ranks.puck#L40) and the independent generic lowering in [`src/compiler/closed.puck:530–545`](../src/compiler/closed.puck#L530) flip the sign bit. Raw −(2⁶³ − 1) therefore ranks **1**. Also `checker/opens.puck:214–216` accepts fixed32, missing from the language list, and both lowerings widen it first. Relative sorting still works, but a zero-based table indexed by rank could be wrong. Specify order preservation with exact raw mappings or normalize valid domains to zero, changing numeric ranks. Recommend preserving the mapping and explicitly defining the supported domain for both fixed widths.

<a id="a2"></a>

### A2 · A signed saturation example is not a bound

**Low** · Confirmed discrepancy

[`spec/arithmetic.md`](../spec/arithmetic.md) §2 and [`spec/lang.md`](../spec/lang.md) §4 use “at most twice a” without a sign precondition. The fixed limits and products in [`src/compiler/evaluator.puck:40–45,534–548`](../src/compiler/evaluator.puck#L40) bound magnitude. With a = −1 and saturated factor 0, the result 0 exceeds −2. A mistaken inequality can invalidate a range argument. Limit the example to nonnegative a or state a magnitude bound. Recommend the latter, |result| ≤ 2|a|, and keep the asymmetric upper endpoint of unit64 explicit.

<a id="a3"></a>

### A3 · What does a FIX code identify?

**Medium** · Ambiguity

[`spec/arithmetic.md`](../spec/arithmetic.md) §§2–3 and [`spec/pir.md`](../spec/pir.md) §3 cite FIX01–04 and FIX06–08 as refusals. [`src/compiler/evaluator.puck:49–59,184–187,545–576,632–635`](../src/compiler/evaluator.puck#L49) returns no result on invalid inputs. [`src/compiler/interpreter.puck:2010–2012`](../src/compiler/interpreter.puck#L2010) maps failure of both evaluators to `.refused`. Source diagnostics in [`src/compiler/checker/tell_math.puck:22–288`](../src/compiler/checker/tell_math.puck#L22) use R codes. No matching FIX strings were found in src. For example, zero division and an invalid shift are distinct on paper but share a generic evaluation failure. Decide whether these are abstract rule identifiers or promised diagnostics. Recommend a rule-to-layer mapping with observable codes, or implement separate tagged failures if tools must consume them. This concerns the reporting contract, independent of whether a check is present.

<a id="a4"></a>

### A4 · Width of integer square root

**Medium** · Ambiguity

[`spec/arithmetic.md`](../spec/arithmetic.md) §3 includes unsigned widths through 256 and describes isqrt without a width limit. [`src/compiler/checker/natives.puck:383–392`](../src/compiler/checker/natives.puck#L383) routes the operation to `checker/wordwise.puck:139–153`, which rejects operands wider than 16 bytes. A u256 operand therefore does not follow the table's apparent general rule. Document a 128-bit upper bound or extend the operation with an exact 256-bit implementation across targets. Recommend the explicit bound unless wider support is needed.

<a id="a5"></a>

### A5 · Draw implementation attribution

**Low** · Confirmed discrepancy

[`spec/arithmetic.md`](../spec/arithmetic.md) §4 ends by attributing simulation draws to Drawn. [`src/compiler/drawn.puck:1–14,1019–1066`](../src/compiler/drawn.puck#L1) generates test inputs. The actual random draw is emitted by [`src/compiler/checker/draws.puck:219–257`](../src/compiler/checker/draws.puck#L219) using [`src/std/procedural/philox.puck:13–48`](../src/std/procedural/philox.puck#L13). A maintainer following the link to trace a tick would inspect a different generator. Point to the lowering alone or explain the distinction between test generation and simulation. Recommend the latter. No disagreement about Philox constants was found.

<a id="l12"></a>

### L12 · Integer division in range proofs

**Medium** · Confirmed discrepancy

**Rule and implementation.** [`spec/lang.md`](../spec/lang.md), Proofs and lifetimes, claims `k * (x / k) <= x` and treats `>> 2` as `/ 4` without constraining the sign of `x`. [`src/compiler/checker/learned.puck:408–421,1138`](../src/compiler/checker/learned.puck#L408) requires a nonnegative integer dividend and a positive constant divisor for this inference. It recognizes right shifts by constants from 0 through 62. See the signed division and shift rules in [`spec/arithmetic.md`](../spec/arithmetic.md), Integers, and the corresponding operations in [`src/compiler/evaluator.puck`](../src/compiler/evaluator.puck). [`cases/last-remainder.puck`](../cases/last-remainder.puck) and [`cases/least-dividend.puck`](../cases/least-dividend.puck) exercise related boundary behavior.

**Example and consequence.** For `x = -3` and `k = 4`, truncation toward zero gives `4 * (-3 / 4) = 0`, greater than −3. Sign extension gives `-3 >> 2 = -1`. Applying the rule to a signed range can yield an invalid bound or an unexpected rejected access.

**Decision.** Recommend stating the nonnegative dividend and positive constant divisor preconditions. A general signed rule would need separate inequalities for the two signs and a correction for shifts of negative values. Changing rounding would affect existing arithmetic and replay.

<a id="l13"></a>

### L13 · A workload cannot sample the full integer range

**High** · Confirmed discrepancy

**Rule and implementation.** [`spec/lang.md`](../spec/lang.md), What a function usually gets, promises uniform draws over declared ranges for workload inputs. [`src/compiler/checker/examples.puck:241–249`](../src/compiler/checker/examples.puck#L241) and [`src/compiler/kinds.puck:62,124`](../src/compiler/kinds.puck#L62) admit 256-bit integers. [`src/compiler/drawn.puck:128,225,322–333,410–421`](../src/compiler/drawn.puck#L128) treats a scalar as one item even when its representation occupies multiple words. [`src/compiler/workloads.puck:55–82,266,299–306`](../src/compiler/workloads.puck#L55) builds one offset per item from five 32-bit draws and uses the offset directly for a full-width range. For smaller domains it reduces modulo the number of values, which in general also introduces bias.

**Example and consequence.** An unrestricted `u256` parameter never reaches 2¹⁶⁰. A branch requiring any of its top 96 bits to be set never runs in that workload. This can distort branch frequencies and the usual cost in [`spec/budget.md`](../spec/budget.md), section 2. The issue concerns estimates. It does not establish a change in simulation results. Compare the narrower workloads in [`cases/workloads-beside-a-number.puck`](../cases/workloads-beside-a-number.puck).

**Decision.** Recommend generating a full-width candidate deterministically and using unbiased range reduction. Add coverage for a branch above 2¹⁶⁰ and reassess affected estimates. Alternatively, restrict unsupported workload ranges or explicitly specify approximate sampling. The former reduces expressiveness and the latter would still leave whole branches unrepresented. See [W03](#w03) for the separate sampling model for loops.

<a id="w01"></a>

### W01 · No aggregate longest-tick calculation in composition

**Medium** · Confirmed discrepancy

[`spec/budget.md`](../spec/budget.md) §2, “Reading an estimate”, attributes to the composer a sum over instance ticks, potential askers and deferred answers. [`src/compiler/composer.puck:438–469,928–935,1002,1205–1269`](../src/compiler/composer.puck#L438) aggregates stack maxima, five operations per pass and memory requirements. No tick-cost accumulator or cost model call is present. [`src/std/contracts/blueprints.puck:277–294`](../src/std/contracts/blueprints.puck#L277) serializes timing targets only, consistent with §1. [`src/node/scheduler.puck:3093–3193`](../src/node/scheduler.puck#L3093) uses observed work.

For an immediate answer with four askers, the composer budgets four question records but supplies no corresponding four-call time estimate. A developer can't use this to assess a timing target. Either implement and expose an advisory model with defined costs for variable paths, or remove the aggregate claim and document the separate per-function model. Recommend the latter unless a consumer needs a whole-tick estimate. No plan format change would be needed.

<a id="w02"></a>

### W02 · Outside-pool memory

**Low** · Suspected issue

[`spec/budget.md`](../spec/budget.md) §6 prescribes subtracting committed pool bytes from Windows `PrivateUsage` or Linux `Private_Clean + Private_Dirty`. [`src/node/scheduler.puck:407–455,3869–3963`](../src/node/scheduler.puck#L407) and `src/stub/host.puck:342ff` manage pools. No matching collection or subtraction was found in `src/stub/{win,linux}/os.puck`, node, compiler or tools. An external measurement process is possible.

For 100 MiB private usage and 60 MiB committed, the rule predicts 40 MiB, with no identified interface for observing it. Decide whether this is advice for external profiling or an engine metric. Recommend labeling it as an external estimate with measurement timing and scope. Implementing counters would improve observability at a platform-specific maintenance cost.

<a id="w03"></a>

### W03 · Loop model uses elements and a wider sample range

**Medium** · Confirmed discrepancy

[`spec/budget.md`](../spec/budget.md) §2 says an unknown loop length is modeled at 100, 200 and 300 iterations. [`src/compiler/priced.puck:417–469`](../src/compiler/priced.puck#L417) and [`src/compiler/costs.puck:39–42`](../src/compiler/costs.puck#L39) choose element counts and switch to 25,600, 51,200 and 76,800 elements to fit the slope when an iteration consumes multiple elements. [`src/compiler/call_times.puck:62–83`](../src/compiler/call_times.puck#L62) distinguishes the fits. See [`src/puckc/README.md`](../src/puckc/README.md) on “by 64” and [`spec/prices.txt`](../spec/prices.txt) on “turn by 128”.

A 64-element iteration requires 400 iterations for the first wide sample. Using the stated counts to reproduce a listing can give a different slope. Recommend documenting the two sampling regimes and units. Enforcing a fixed iteration count instead changes existing estimates and comparison baselines.

[Back to index](#index-by-subject)

## Composition, layout and migration

<a id="w06"></a>

### W06 · The v1 plan target list omits WebGPU

**Medium** · Confirmed discrepancy

[`spec/plan.md`](../spec/plan.md) §2 lists target 1 (SPIR-V) in v1. [`spec/frame.md`](../spec/frame.md) §4 and [`spec/web.md`](../spec/web.md) §6 include 2 (WGSL). [`src/puckc/builds.puck:1247`](../src/puckc/builds.puck#L1247) selects a target, [`src/compiler/composer.puck:1015`](../src/compiler/composer.puck#L1015) writes that one frame program, and [`src/node/plans.puck:243–245`](../src/node/plans.puck#L243) rejects more than one or a mismatch. [`src/gpu/web/card.puck:82`](../src/gpu/web/card.puck#L82) selects 2, defined and exercised in [`src/std/contracts/frameprograms.puck:9,104–112`](../src/std/contracts/frameprograms.puck#L9).

A third-party reader following the plan table might reject a valid web plan or produce a sorted list containing both programs that neither node accepts. Recommend specifying zero programs for headless plans and one platform-specific program otherwise, with both target values. Supporting portable multi-target plans would require changing readers and deciding how unused programs affect hashes.

<a id="w07"></a>

### W07 · Ordering inside the world block

**Medium** · Ambiguity

[`spec/layout.md`](../spec/layout.md) §6 says to sort each group in `_world` by key. Its ask field keys use the target world and export, while [`spec/plan.md`](../spec/plan.md) §2 gives asks the port key. [`src/compiler/composer.puck:255–257,562–613,679–702`](../src/compiler/composer.puck#L255) sorts ports by their declared names before generating field keys. It appends `data_<name>` after the answer rows. `prev_` shadows are readable ([`src/node/scheduler.puck:2032–2038,2078–2080`](../src/node/scheduler.puck#L2032)) but no corresponding emission was found in `Composer.furnish`. The placement of data relative to shadows isn't specified.

If ports `a` and `z` ask `W.z` and `W.a` respectively, the declared names and generated keys order those fields differently. This changes offsets and hashes. Recommend specifying the existing sort key for each group, the data prefix and position, and whether shadow fields are reserved. Sorting by generated identity instead may make port renames less disruptive but changes existing layouts.

<a id="w09"></a>

### W09 · Compiler and node accept different layout encodings

**Medium** · Confirmed discrepancy

[`spec/layout.md`](../spec/layout.md) §§4–5 require unique structural types in first post-order, valid keys, and maximal nonzero default runs. [`src/compiler/layout_writer.puck:176–207,490–535,620–656,683–743`](../src/compiler/layout_writer.puck#L176) checks keys and can regenerate a descriptor to check canonical form. [`src/std/contracts/layouts.puck:137–178,257–415,665–678`](../src/std/contracts/layouts.puck#L137) checks sizes, dependencies and extent but omits some canonical checks. [`src/node/scheduler.puck:748–768`](../src/node/scheduler.puck#L748) opens the descriptor with the latter reader.

For a zero-initialized byte field, a literal default run containing one zero writes the same value as no run. The node can open both byte sequences, with different layout names and unnecessary migrations. Recommend agreeing where canonical validation is mandatory and testing both readers with shared invalid fixtures. Requiring canonical bytes at every boundary raises load cost. Validating once before publication is cheaper but would require a clear trust boundary and guarantees for local plans as well.

<a id="w10"></a>

### W10 · Joint edits can diverge after their first ticks

**High** · Ambiguity

[`spec/plan.md`](../spec/plan.md) §4 promises atomic switching for co-edited worlds and says a failed first tick rolls back the switch. [`spec/input.md`](../spec/input.md) §6 says that releases offered together all refuse if one refuses. [`src/node/scheduler.puck:2461–2501,3330–3355`](../src/node/scheduler.puck#L2461) coordinates preparation and migration of live edits. Scheduled offers use a per-world path (2506–2519, 3759–3763). After execution, `end_tick` and `fail_tick` (2147–2166, 2291–2333, 3164–3175) commit or revert first ticks independently.

Suppose A and B both change a question layout. Migration succeeds for both, then B faults on its first new tick. A keeps its new layout while B reverts and stops. The pair can no longer communicate normally. Decide whether the transaction ends at migration, or includes each first tick and its externally visible effects. Recommend explicitly limiting atomicity to preparation and migration for live co-edits and defining recovery for peers of a stopped world. All-or-none first ticks would need staging for state, published frames, answers and chain entries, potentially across different rates. Clarify whether independently scheduled offers count as co-edits.

<a id="w11"></a>

### W11 · Migration control-flow bounds are incomplete

**Medium** · Confirmed discrepancy

[`spec/plan.md`](../spec/plan.md) §6 prohibits nested `repeat` and an `unless` that escapes the repeated body. [`src/std/contracts/migrations.puck:59–108,145–190,205–222,247–292`](../src/std/contracts/migrations.puck#L59) uses extra iterations (`count − 1`) to detect nesting, and checks a positive skip but not its target against the enclosing body. Both [`src/node/plans.puck:408–431`](../src/node/plans.puck#L408) and [`src/std/contracts/blueprints.puck:257–266`](../src/std/contracts/blueprints.puck#L257) use this decoder.

A one-iteration outer repeat has zero extra turns, so an inner repeat can be read as top-level. A false `unless` in the last place of a repeat can skip the next operation outside the loop. This can change which state a noncanonical migration produces. Recommend validating all skip and body extents before running the program, including count 1 and the last operation in a loop. Specifying nested loops instead would need a different execution model and a bound on total work.

<a id="w12"></a>

### W12 · Composition and loading have different capacity limits

**Medium** · Missing documentation

[`spec/plan.md`](../spec/plan.md) §2, [`spec/budget.md`](../spec/budget.md) §§2,5 and [`spec/layout.md`](../spec/layout.md) §§2–4 describe variable-length lists and nested types. The compiler permits extra pools ([`src/compiler/worlds.puck:1346–1438`](../src/compiler/worlds.puck#L1346)). [`src/stub/plan.puck:99–134`](../src/stub/plan.puck#L99) rejects over 65,536 blocks, 256 targets or 64 pools. [`src/node/scheduler.puck:710–752`](../src/node/scheduler.puck#L710) also bounds plans to 16 MiB and layout type storage to 1,048,576 entries. [`src/std/contracts/layouts.puck:88–92,257–415,420–434`](../src/std/contracts/layouts.puck#L88) caps nesting at 16 and fact terms at 4. [`src/std/contracts/measures.puck:9–15,135–143`](../src/std/contracts/measures.puck#L9) caps values at 2³¹ − 1 bytes. See [L7](#l7) for the separate population capacity disagreement. These differ in scope from generic type nesting ([`src/compiler/checker/types.puck:162`](../src/compiler/checker/types.puck#L162) and [`src/compiler/pir.puck:38`](../src/compiler/pir.puck#L38)) and draft type counts ([`src/compiler/layout_writer.puck:57`](../src/compiler/layout_writer.puck#L57)).

A node budget with the five required pools and 60 additional named pools can pass the declaration logic and exceed the stub parser's limit. Deeply nested state may fail later than ordinary types. Recommend agreeing on producer limits for portable plans and diagnosing excesses before writing them. A separate table of implementation limits would permit future growth but leave producers responsible for selecting a compatible target.

<a id="w13"></a>

### W13 · Function-body digest has no identified consumer

**Medium** · Suspected issue

[`spec/plan.md`](../spec/plan.md) §1 says a body digest covers the module name, LF, printed PIR including push block and callees, and links [`src/compiler/images.puck`](../src/compiler/images.puck). That module's `digest` and `signature` (220–233) name bytes and ABI signatures. The identifiable function cache key uses structured rows ([`src/compiler/code_keys.puck:148–233`](../src/compiler/code_keys.puck#L148), [`src/compiler/kept_steps.puck:120–153`](../src/compiler/kept_steps.puck#L120)) and references separately ([`src/compiler/reached.puck:225–239,319–326`](../src/compiler/reached.puck#L225)). [`src/compiler/sessions.puck:1205–1231`](../src/compiler/sessions.puck#L1205) prints merged PIR for another purpose. No path producing the stated concatenation was found.

A tool hashing a listing as described cannot reproduce a function cache key. Recommend identifying any independent consumer before deciding whether to retain a separate digest protocol or remove that statement. Conflating it with the cache key would freeze private compiler serialization details.

<a id="w14"></a>

### W14 · Plan validation depends on the reader

**Medium** · Confirmed discrepancy

[`spec/plan.md`](../spec/plan.md) §§2 and 7 prescribe canonical bytes and error classes and refer to `Plan.Validate`. [`src/std/contracts/blueprints.puck:297–345`](../src/std/contracts/blueprints.puck#L297) handles shared serialization, [`src/stub/plan.puck:65–112`](../src/stub/plan.puck#L65) extracts a subset, and [`src/node/plans.puck:215–254,457–495,519–545`](../src/node/plans.puck#L215) does cross-record checks. There is no single validator of that name. The node classifies a truncated final budget with the original declared lengths as `plan_rest` (`PLN99`), while truncation in the sim section gives `plan_cut` (`PLN01`). The stub skips the reserved header word at offset 28, and the node checks it. At [`src/node/plans.puck:534`](../src/node/plans.puck#L534) sentinel targets skip graph validation without checking their zero ordinal.

Tools can disagree on which bytes constitute a plan and what diagnostic to show. Recommend a shared conformance matrix covering the full reader, subset reader and composer, plus an explicit precedence for truncation versus noncanonical lengths. A single full parser reduces drift but increases launcher footprint. A documented subset is viable if every path to execution has a full check first.

[Back to index](#index-by-subject)

## Device input and output

<a id="w19"></a>

### W19 · Exported arrays can pass the type check and lose data

**Medium** · Missing documentation

[`spec/input.md`](../spec/input.md) §8 gives a sound rate of 8,000–192,000 sample pairs per second, a command table and per-place haptics. [`src/compiler/worlds.puck:821–837`](../src/compiler/worlds.puck#L821) checks the array element type with a prefix test, without checking these lengths (see [`cases/refused/W018-1.puck`](../cases/refused/W018-1.puck)). [`src/node/stages.puck:13–17,46–52`](../src/node/stages.puck#L13) discards a tick with more than 4,096 stereo samples or insufficient ring space. [`src/node/seats.puck:54–72,94–98,203–238`](../src/node/seats.puck#L54) uses at most 128 binding rows ([`src/std/input/bindings.puck:30`](../src/std/input/bindings.puck#L30)), indexes haptics by place within the seat and substitutes at-rest effects when missing.

A 10 Hz world exporting 4,800 pairs per tick meets the stated 48 kHz rate but produces silence. A binding in row 129 has no effect. Multiple seats can alias effect index 0. Recommend defining portable limits, how seats map to effects and overflow behavior. Check static shape errors during composition. Keeping best-effort truncation permits more plans to run, but authors need diagnostics to distinguish invalid requests from unavailable devices.

<a id="w20"></a>

### W20 · One world's ticks can keep another world's haptics running

**High** · Confirmed discrepancy

[`spec/input.md`](../spec/input.md) §8 promises that a world's effects end 250 ms after its last tick. [`src/node/scheduler.puck:2196–2214`](../src/node/scheduler.puck#L2196) calls the request path for each world with players. [`src/node/seats.puck:203–238`](../src/node/seats.puck#L203) preserves effects for players whose focus is elsewhere and republishes all four entries. [`src/std/input/inputrequests.puck:12–16,39–59`](../src/std/input/inputrequests.puck#L12) updates a single timestamp for the entire array. The example at 62–72 tests one publication and timeout.

If player 0's world stops while rumbling and player 1's world keeps ticking, the latter can repeatedly refresh the old effect. [`src/node/scheduler.puck:2301`](../src/node/scheduler.puck#L2301) clears request flags for a stopped front world, without clearing that entry. Recommend tracking the last update per player or device, resetting on reassignment, and testing two worlds with different tick rates and stops. Clearing all effects on any stop is simpler but interrupts unrelated players.

<a id="w22"></a>

### W22 · First or last eight timed presses

**Medium** · Confirmed discrepancy

[`spec/input.md`](../spec/input.md) §7, “Player input for each tick”, specifies the last eight presses in `PlayerDevices.State`. [`src/std/input/devices.puck:376–405,933–953`](../src/std/input/devices.puck#L376) appends changes in event order, walks forward and stops adding presses at eight. [`src/std/input/playerdevices.puck:43–44,97–107`](../src/std/input/playerdevices.puck#L43) provides the capacity and earliest-first accessor. [`src/node/seats.puck:151–166`](../src/node/seats.puck#L151) embeds this record in the sealed input.

For nine distinct key presses between ticks, the timed list includes keys 1–8 rather than 2–9. The separate key bitset can still show key 9. Recommend choosing explicitly which end to retain before relying on this record for ordered combos. Keeping the earliest eight preserves existing recorded behavior. Retaining the latest eight preserves the specified most recent action but changes live input and future recordings.

<a id="w23"></a>

### W23 · Device numbers can follow a slot

**Medium** · Confirmed discrepancy

[`spec/input.md`](../spec/input.md) §7 says device numbers persist whenever the device returns. The gamepad assignment at [`src/std/input/devices.puck:318–340`](../src/std/input/devices.puck#L318) relies on those numbers. While [`src/std/input/gamepadreports.puck:127–135`](../src/std/input/gamepadreports.puck#L127) can use a reported name, XInput sets the number from the slot index ([`src/os/win/wingamepads.puck:663–676`](../src/os/win/wingamepads.puck#L663)). In a browser it is 100 plus the gamepad index ([`src/stub/web/page.js:268–283`](../src/stub/web/page.js#L268) and [`src/os/web/webinput.puck:168–181`](../src/os/web/webinput.puck#L168)). [`spec/web.md`](../spec/web.md) §7 acknowledges that identical devices cannot be distinguished after a reload.

If two controllers disconnect and return with exchanged indices, the physical controllers can follow different players. Recommend spelling out the scope of each backend's identity and providing explicit player reassignment when identity is unavailable. Requiring persistent IDs across reconnects would exclude devices whose backend supplies only an index.

<a id="w24"></a>

### W24 · Event loss and partial device reports

**Medium** · Ambiguity

[`spec/input.md`](../spec/input.md) §7 permits dropping ordinary events on a full ring but calls for driver recovery with the next report. [`src/std/input/devices.puck:85–92,218–240`](../src/std/input/devices.puck#L85) rejects one event at a time. [`src/std/input/gamepadreports.puck:50–95`](../src/std/input/gamepadreports.puck#L50) updates the reported gamepad state only on successful enqueue, but lines 251–277 enqueue the five motion pairs independently and ignore failed writes. [`src/os/web/webinput.puck:104–109,143`](../src/os/web/webinput.puck#L104) also ignores failure on blur and leave. [`src/node/scheduler.puck:4042–4048`](../src/node/scheduler.puck#L4042) depends on the reader observing leave to expedite a save. Compare the explicit retry for size and close on Windows ([`src/os/win/win.puck:508–512`](../src/os/win/win.puck#L508)).

With two free entries, only the first two motion pairs can be delivered. A full ring can also drop the page's last leave request. Specify which reports may be incomplete, what is retried and how priority events survive overflow. Recommend reserving a complete motion report or dropping it as a unit, and latching lifecycle events separately. Documenting all streams as lossy is cheaper but makes stale input and a missed final save possible.

<a id="p19"></a>

### P19 · Nonstandard gamepads are interpreted as standard

**Medium** · Confirmed discrepancy

**Contract and observation.** [`spec/web.md`](../spec/web.md) §7 and [`spec/input.md`](../spec/input.md) §7 describe standard-mapped devices. [`src/stub/web/page.js:267–280`](../src/stub/web/page.js#L267) tests only connected, then reads fixed axis and button positions. [`src/os/web/webinput.puck:82–90,168–195`](../src/os/web/webinput.puck#L82) applies the standard map to browser indices 0–7. A device with an empty mapping string and a different button order can report its first button as south.

**Consequence and choice.** The wrong controls reach the player's tick, including in recorded inputs. Filter nonstandard devices with a clear message or support explicit per-device maps. Recommend filtering until a validated mapping is available, and describing the index limit.

<a id="p20"></a>

### P20 · Input pixels and framebuffer pixels use different scales

**Medium** · Ambiguity

**Contract and observation.** [`spec/web.md`](../spec/web.md) §§6–7 calls input coordinates pixels of the picture. [`src/stub/web/page.js:104,203–211`](../src/stub/web/page.js#L104) uses client dimensions and client positions. [`src/stub/web/card.js:122–136`](../src/stub/web/card.js#L122) multiplies dimensions by devicePixelRatio before submitting to [`src/gpu/web/card.puck:233–240`](../src/gpu/web/card.puck#L233). At ratio 2, the center of an 800-pixel CSS canvas has x = 400 in input and x = 800 in the 1,600-pixel framebuffer.

**Consequence and choice.** Code that compares these raw quantities can misplace a cursor. Define separate CSS and framebuffer coordinates and give the conversion, or convert the input records themselves, changing recorded values. Recommend preserving distinct spaces and documenting the conversion and rounding.

<a id="p21"></a>

### P21 · Network opt-in is lost on the author launch path

**Medium** · Confirmed discrepancy

**Contract and observation.** [`spec/web.md`](../spec/web.md) §10 describes ?network for the page. [`src/stub/web/page.js:426–428,570–576,609–615`](../src/stub/web/page.js#L426) passes --network to direct play only. A seed, source edit or saved older version triggers author(), which omits the flag. [`src/puckc/running.puck:734–735,1024`](../src/puckc/running.puck#L734) forwards network only when set.

**Consequence and choice.** The same world can stop exchanging datagrams when reopened with a seed or edited. Forward the explicit query on every equivalent launch, or define a separate author opt-in and explain it in the editor. Recommend forwarding the existing explicit opt-in consistently.

[Back to index](#index-by-subject)

## Native interfaces, images and workers

<a id="p31"></a>

### P31 · Version 6 Boot fields occupy different offsets

**High** · Confirmed discrepancy

**Contract and observation.** [`spec/abi.md`](../spec/abi.md) §1 Boot puts flags at 92, ticks at 96, frames at 104, supplied data count at 112 and reserved zero at 116. In [`src/std/contracts/boots.puck:20–37`](../src/std/contracts/boots.puck#L20) they occur at 100, 104, 112, 92 and 96 respectively under [`spec/layout.md`](../spec/layout.md) §2. Both layouts are 120 bytes. [`src/stub/stub.puck:425–440`](../src/stub/stub.puck#L425) and [`src/node/scheduler.puck:274–277,1533,4614`](../src/node/scheduler.puck#L274) use the same implementation type. `boots.puck:81–107,111–176` tests structure via that type. A conforming writer setting record bit 0 and no data supplies a count of one to the implemented decoder. Its length check rejects this with ABI06. A tick limit at 96 can instead occupy the reserved and flags words.

**Consequence and choice.** Independent readers can reject valid launches or act on the wrong flags and limits. Keep the published order and move the struct fields, or publish the implemented order and revise independent readers. Recommend the published order, with byte-offset assertions for every field, explicit reserved-zero handling and an independent launch fixture. Decide versioning for any retained external records. Keep both sides synchronized.

<a id="p01"></a>

### P01 · Scope of unwind verification

**Low** · Ambiguity

**Contract and observation.** [`spec/executables.md`](../spec/executables.md) §1 says both tables are checked at every instruction. [`src/compiler/emitter.puck:709,790–811`](../src/compiler/emitter.puck#L709) calls Unwound.Trial.holds only for placed notes with nonzero size and a known incoming state. [`src/compiler/unwound.puck:286–315`](../src/compiler/unwound.puck#L286) reconstructs the two frames there. An unreachable nonempty note with before[i] == 0 bypasses the comparison. The static predicate is confirmed. Whether every emitted instruction has a reachable note is a separate question.

**Consequence and choice.** An implementer cannot infer whether dead machine code must also have independently validated metadata. Require validation of all emitted bytes that start instructions (needs an expected frame for dead paths), or require all reachable instruction boundaries and show the emitter covers them. Recommend the latter with an explicit coverage assertion for multi-instruction notes.

<a id="p02"></a>

### P02 · ELF version indices can exceed the encoded field

**Medium** · Confirmed discrepancy

**Contract and observation.** [`spec/executables.md`](../spec/executables.md) §§1–2 assigns distinct library/version pairs sequential numbers from 2. [`src/compiler/executables.puck:20–26,184–190`](../src/compiler/executables.puck#L20) accepts up to 2^20 imports. [`src/compiler/elf.puck:115–116,261–285,370–375,533–550`](../src/compiler/elf.puck#L115) numbers pairs in u32, clamps the version record index to u16 and writes only the low two bytes of the symbol's index. No representability check appears at this writer boundary. For 65,535 distinct versioned symbols with distinct versions, the last pair needs index 65,536. Its two encodings become 65,535 and 0. This is a constructed writer input, not a reproduced build.

**Consequence and choice.** Distinct imports can lose their required version, even while the mapped size fits. Restrict the accepted set and reject excess pairs up front, or split an executable into separately linked components, at significant complexity. Recommend rejecting before emission after establishing the usable ELF index range, including reserved values. Include the function and import count limits when defining that envelope.

<a id="p03"></a>

### P03 · Unwind record validation stops at the header boundary

**Medium** · Ambiguity

**Contract and observation.** [`spec/image.md`](../spec/image.md) §2 requires version-1 UNWIND_INFO in const and lists invalid unwind tables under PKM09. [`src/compiler/images.puck:295–313`](../src/compiler/images.puck#L295) uses Unwinding.describe to emit the records. [`src/stub/pkm.puck:158–183`](../src/stub/pkm.puck#L158) checks row ordering, ranges, alignment and space for the first four bytes only. [`src/stub/map.puck:122–131`](../src/stub/map.puck#L122) passes the rows to the OS. Changing the version in an otherwise present four-byte record does not change the parser's result.

**Consequence and choice.** Producers and independent readers can disagree about which defects must be diagnosed before registration. Require the stub to validate the complete record and its chains, increasing loader complexity, or specify the parts guaranteed by the producer separately from the checks required at load time. Recommend an explicit split with at least version and record extent checked before registration.

<a id="p04"></a>

### P04 · Mapping failure statuses overlap

**Medium** · Ambiguity

**Contract and observation.** [`spec/image.md`](../spec/image.md) §6 assigns OS allocation/store read failure to 100, absence or verification failure to PKM20 and insufficient code pool space to 101. [`spec/budget.md`](../spec/budget.md) §5 includes commit failure in BUD04. [`src/stub/host.puck:239–254`](../src/stub/host.puck#L239) returns PKM20 for every failed plan open, including a store failure. [`src/stub/map.puck:65–73`](../src/stub/map.puck#L65) returns 100 on a refused image read. [`src/stub/pool.puck:48–71`](../src/stub/pool.puck#L48) returns null both on exhaustion and OS commit failure, which `map.puck:107–108` converts to 101. [`src/node/scheduler.puck:871–879`](../src/node/scheduler.puck#L871) retries diagnostics for 20 and interprets 101 as room exhaustion.

**Consequence and choice.** A failed plan read and a failed image read can trigger different recovery paths for the same storage failure. A failed commit can look like an undersized pool. Define priority by operation and align the table with the observed distinctions, or preserve causes across layers and distinguish storage, commit and capacity. Recommend preserving causes while keeping BUD04 as the common budget category where applicable.

<a id="p05"></a>

### P05 · Full retirement queue can lose a mapping

**High** · Confirmed discrepancy

**Contract and observation.** [`spec/abi.md`](../spec/abi.md) §§5–6 and [`spec/image.md`](../spec/image.md) §7 require deferred reclamation after the worker epoch. [`src/stub/host.puck:262–299`](../src/stub/host.puck#L262) retries insertion into 256 slots 100,000 times, reclaiming and sleeping after misses. It then returns without inserting the handle or reporting failure. A worker that stays active in an old epoch through every attempt can keep all slots occupied. The 257th retirement would never reach [`src/stub/map.puck:214–225`](../src/stub/map.puck#L214) even after the worker exits. Reachability under normal scheduling is unmeasured.

**Consequence and choice.** The code extent, cells and retained file views can remain allocated for the process lifetime. Waiting without a limit preserves ownership but can stall the caller. Alternatively, retain the pending handle in a bounded owner and propagate backpressure before more plans are accepted. Recommend explicit backpressure and testing eventual release after a delayed worker.

<a id="p06"></a>

### P06 · Unwind deregistration failure is ignored

**High** · Missing documentation

**Contract and observation.** [`spec/image.md`](../spec/image.md) §§5,7 calls for rollback on failure and removal of registered unwind rows before returning pages. [`src/stub/win/os.puck:534–539`](../src/stub/win/os.puck#L534) returns whether RtlDeleteFunctionTable succeeded. [`src/stub/map.puck:214–225`](../src/stub/map.puck#L214) discards the result and calls Pool.give unconditionally, including during rollback at line 53. [`src/stub/pool.puck:78–87`](../src/stub/pool.puck#L78) decommits and marks the range free. Linux removal always succeeds in [`src/stub/linux/os.puck:515`](../src/stub/linux/os.puck#L515).

**Consequence and choice.** If removal fails with the registration still active, the OS could consult released or reused memory. No such OS failure was induced. Quarantine affected extents and report a failure, consuming capacity, or terminate the process on this condition, sacrificing availability. Recommend quarantine until successful removal, with a defined shutdown policy if cleanup cannot finish.

<a id="p32"></a>

### P32 · Native wait and wake have different edge semantics

**Medium** · Confirmed discrepancy

**Contract and observation.** [`spec/abi.md`](../spec/abi.md) §5 limits wake to the requested count and associates wait results 0, 1 and 2 with wake, mismatch and timeout. [`src/stub/host.puck:439–449`](../src/stub/host.puck#L439) forwards the arguments. [`src/stub/win/os.puck:866–874,1437–1443`](../src/stub/win/os.puck#L866) broadcasts for zero or more than 64, rounds finite waits up to milliseconds and maps non-timeout API failures to wake. [`src/stub/linux/os.puck:750–757,935`](../src/stub/linux/os.puck#L750) passes a bounded count to futex, caps finite seconds and treats interruption as wake. Both treat u64.MAX as infinite. Windows wake(word, 0) can therefore wake all waiters. The scheduler generally requests one and rechecks after a wait (`scheduler.puck:2218,4063–4077`). See P16 for the separate web status loss.

**Consequence and choice.** Callers cannot infer that a word changed from status 0, or expect identical timeout granularity. Define zero as a no-op with an explicit broadcast sentinel and require rechecking, or adopt the Windows special counts everywhere. Recommend the former and document interruption, rounding and the infinite timeout. Test the same status and count matrix on each host.

<a id="p33"></a>

### P33 · Claim order versus entry order in each

**Medium** · Ambiguity

**Contract and observation.** [`spec/abi.md`](../spec/abi.md) §5 says calls begin in index order. [`src/stub/team.puck:240–280,292–299`](../src/stub/team.puck#L240) allocates indices with atomic addition, then invokes the target separately. Index 0 can be claimed before index 1 but enter the target after it. [`src/node/scheduler.puck:3109–3110`](../src/node/scheduler.puck#L3109) performs separate joined batches for sealing and ticking.

**Consequence and choice.** A caller relying on ordered visible actions inside the targets could observe a different order. Guarantee ordered assignment only and require independent targets, or serialize an explicit initialization step before parallel work at extra cost. Recommend ordered assignment and a stated join boundary, preserving the stronger wording until agreed.

<a id="p34"></a>

### P34 · Callback registration while changing generations

**High** · Suspected issue

**Contract and observation.** [`spec/abi.md`](../spec/abi.md) §6 requires pinning before checking a target and draining callbacks at takeover. [`src/stub/gates.puck:26–38,44–71`](../src/stub/gates.puck#L26) reads the target separately from the closing and open flags. [`src/stub/host.puck:420–434`](../src/stub/host.puck#L420) drains existing pins, resets gates and resumes workers. [`src/stub/stub.puck:511–522`](../src/stub/stub.puck#L511) then releases the old mapping. It is unclear whether callbacks arriving during the closed interval must have finished reading gate state before a subsequent registration reopens the same index. The current scheduler rejects takeover at `scheduler.puck:3883`. [`src/os/win/win.puck:270–290`](../src/os/win/win.puck#L270) registers and closes gate 0.

**Consequence and choice.** A future node taking over needs a defined guarantee that a callback uses the matching generation throughout. Require callback sources to stop until reset and registration complete, or synchronize acquisition of a single generation and gate record. Recommend defining and checking the latter before supporting takeover. This is an interleaving question, with no observed failure in the current scheduler.

<a id="p35"></a>

### P35 · Identity of a retired mapping during concurrent reclamation

**High** · Suspected issue

**Contract and observation.** [`spec/abi.md`](../spec/abi.md) §6 and [`spec/image.md`](../spec/image.md) §7 require a worker to observe the relevant retirement epoch. [`src/stub/host.puck:262–307`](../src/stub/host.puck#L262) checks an epoch before claiming the slot by handle alone. Calls to reclaim can overlap through wait, quiescent and unmap (`host.puck:439–456` and [`src/node/scheduler.puck:699,887,4063,4575,4716`](../src/node/scheduler.puck#L699)). [`src/stub/map.puck:40–54,214–225`](../src/stub/map.puck#L40) allocates and releases mapping addresses. A reused handle in a recycled slot has a different epoch. The source does not establish that a check and a later claim always refer to the same retirement when an address is reused.

**Consequence and choice.** The worker-lifetime guarantee depends on identity across the whole operation. Serialize reclamation, or claim the slot before testing its epoch and release the claim if readers remain. Recommend first checking this invariant under controlled scheduling and address reuse, then retaining a single validated identity throughout reclamation. No address reuse or premature release was demonstrated. P05 concerns queue capacity independently.

<a id="p36"></a>

### P36 · Which boundary forbids optional float results

**Medium** · Ambiguity

**Contract and observation.** [`spec/abi.md`](../spec/abi.md) §1 forbids float32? across modules. [`spec/lang.md`](../spec/lang.md) allows optional floating-point returns. src/std/text/{decimals:812,json:2041}.puck exports and calls one across source modules. [`src/compiler/checker/faces.puck:338–349,391–426`](../src/compiler/checker/faces.puck#L338) accepts the payload type and writes i32 as placeholder signature text. [`src/compiler/interfaces.puck:526–530`](../src/compiler/interfaces.puck#L526) represents an optional by payload and flag. `linker.puck:190–212` derives the machine signature from lowered values. A call between source modules linked into the same image need not cross an image boundary.

**Consequence and choice.** Authors and external toolmakers cannot infer where enforcement occurs or which text is canonical for this case. Specify the restriction at the image boundary and reject such imports and exports there, or define a portable float-plus-flag signature and remove the special case. Recommend checking a separately linked producer and consumer before deciding, and explicitly distinguishing source modules from linked images.

<a id="p37"></a>

### P37 · Exact MXCSR at every call and return

**Medium** · Suspected issue

**Contract and observation.** [`spec/abi.md`](../spec/abi.md) §§1–2 gives an exact register value of 0x1F80 at every boundary. [`src/compiler/thunks.puck:92–116,121–162,169–189`](../src/compiler/thunks.puck#L92) sets that value on foreign inbound entry and restores the caller's register afterwards. No matching reset was apparent for ordinary returns, outgoing foreign calls or process start. Floating-point status flags can change independently of the rounding and exception controls. A calculation that rounds an inexact value is a relevant test.

**Consequence and choice.** A literal whole-register comparison may disagree with the intended arithmetic environment even when control bits are correct. Require full normalization on every boundary at a cost, or define exact control bits and specify the status flags separately. Recommend the latter after checking the generated code and intended callers. Register state was not sampled.

<a id="p38"></a>

### P38 · Long diagnostic lines and last-line ownership

**Medium** · Missing documentation

**Contract and observation.** [`spec/abi.md`](../spec/abi.md) §5 says log appends one atomic UTF-8 line with LF. [`src/stub/host.puck:157–176`](../src/stub/host.puck#L157) caches up to 1024 bytes outside the output mutex. [`src/stub/terminal.puck:200–228,262–296`](../src/stub/terminal.puck#L200) serializes stdout within the process but truncates the file payload at 3500 bytes and adds a suffix. A UTF-8 character crossing that byte boundary can be split. For inputs of at least 4096 bytes stdout and the added newline use separate writes. [`src/stub/stub.puck:531–536`](../src/stub/stub.puck#L531) uses the cached text for exit diagnostics.

**Consequence and choice.** The terminal, file and exit message may differ. Define a common bounded UTF-8 line with explicit truncation, or promise complete output at a specific sink and label the other sinks as summaries. Recommend naming each sink and its limit, preserving UTF-8 boundaries and updating the cached line under the same lock as the write. The release log is also described in [`spec/release.md`](../spec/release.md) §4, Player messages and log rotation.

<a id="p39"></a>

### P39 · Gate failure diagnostics have no distinct return channel

**Low** · Ambiguity

**Contract and observation.** [`spec/abi.md`](../spec/abi.md) §5 assigns ABI05 to invalid index and ABI04 to invalid class, and says registration failure returns null. [`src/stub/gates.puck:41–53`](../src/stub/gates.puck#L41) returns false for both. [`src/stub/host.puck:458–461`](../src/stub/host.puck#L458) returns null without logging a code. Index 64 and class 7 are indistinguishable to the caller.

**Consequence and choice.** The references may be design labels or promised observable diagnostics. Define them as classifications with null as the sole result, or expose the specific cause through diagnostics. Recommend preserving null and specifying where each code is reported if it is meant to be observable. See [A3](#a3) for the analogous distinction in arithmetic diagnostics.

[Back to index](#index-by-subject)

## Compiler IR, shaders and display

<a id="p27"></a>

### P27 · Shader integer saturation stops short of the maximum

**High** · Confirmed discrepancy

**Contract and observation.** [`spec/pir.md`](../spec/pir.md) §3 promises saturation to i32 or u32 for shade floor and shade nearest. [`spec/lang.md`](../spec/lang.md) describes sat(floor(x)) and sat(round(x)). [`src/compiler/checker/shading.puck:219–232`](../src/compiler/checker/shading.puck#L219) accepts arbitrary float32. [`src/compiler/shaders.puck:205–214`](../src/compiler/shaders.puck#L205) clamps rounded floats to 0x4EFFFFFF or 0x4F7FFFFF before conversion. The shared shader graph also feeds WGSL (`wgsl.puck:174–177,265`). Those bit patterns represent 2³¹ − 128 and 2³² − 256. A finite signed input of exactly 2³¹ therefore converts to 2147483520, short of 2147483647. The same holds for unsigned 2³² and 4294967040.

**Consequence and choice.** Shaders relying on maximum-value sentinels or endpoint mapping can miss the endpoint. Select the integer maximum for finite overflow after a safe conversion, or standardize the smaller float-representable caps at the cost of different saturation rules. Recommend integer endpoint selection and tests just below, at and above the limits on both targets. Check NaN separately because the general floating-point contract leaves NaN results unspecified.

<a id="p28"></a>

### P28 · The verifier accepts counter writes the back ends cannot honor

**High** · Confirmed discrepancy

**Contract and observation.** [`spec/pir.md`](../spec/pir.md) §3.6 specifies stamp u64 with a constant selector. [`src/compiler/steps.puck:78,231–234`](../src/compiler/steps.puck#L78) gives stamp the atomic Wprr0 form. [`src/compiler/pir.puck:245–250`](../src/compiler/pir.puck#L245) and `verifier.puck:86,280–297,582–590,655–697` allow u32 and a parameter operand. [`src/compiler/selection.puck:3866–3876`](../src/compiler/selection.puck#L3866) uses u64 and substitutes counter zero when the operand is not an immediate. `forms.puck:736–738` and `wasm_code.puck:748–754` write eight bytes. A producer allocating four bytes according to the accepted type disagrees with the eight-byte store. Generated probes at `probes.puck:232–292,298–354` use constant u64 selectors as specified.

**Consequence and choice.** Handwritten PIR can therefore disagree with the backend on destination size or counter selection. Restrict verification to constant u64 selectors and u64 results or implement widths and dynamic selection in all targets with a hardware support policy. Recommend the verifier restriction plus negative parser-to-back-end cases. No ordinary source-language caller was found.

<a id="p29"></a>

### P29 · Scope of consistency checks for proof metadata

**Medium** · Ambiguity

**Contract and observation.** [`spec/pir.md`](../spec/pir.md) §3.3 rejects contradictions with known bounds but does not say whether the proof itself must describe a nonempty set after applying nonzero. [`src/compiler/pir_text.puck:700–703`](../src/compiler/pir_text.puck#L700) accepts both fields. `verifier.puck:773–813` checks order, intersection and whether the operand was already known to be zero. For an unknown u32 parameter, prove %x, 0, 0, nonzero passes and known() certifies the result as a nonzero divisor (817–828). No value can satisfy this. `evaluator.puck:146–151` refuses the claim for every concrete value. `edited.puck:583–599` can replace a contradicted claim with 1, outside the interval.

**Consequence and choice.** A malformed producer can supply inconsistent optimizer facts. Reject empty intersections including the nonzero flag, or explicitly permit unreachable contradictions and require elimination before use. Recommend rejection for a self-contradiction even when the operand is unknown. Keep separate the existing treatment of valid proofs made unreachable by specialization.

<a id="p30"></a>

### P30 · Numbered built-ins can turn into ordinary shader locations

**Medium** · Confirmed discrepancy

**Contract and observation.** [`spec/pir.md`](../spec/pir.md) §5 requires a unique vertex position result. [`src/compiler/pir_text.puck:429–435`](../src/compiler/pir_text.puck#L429) permits numbers on any binding. `verifier.puck:1504–1548` compares complete binding records, checks position by name and checks built-ins by name and type without requiring an absent number. A lone float32x4 @position(0) can satisfy the position test. [`src/compiler/shaders.puck:631–648`](../src/compiler/shaders.puck#L631) treats every numbered binding as a location, so this becomes location 0 and leaves the vertex stage without a position. Likewise @position and @position(1) look distinct.

**Consequence and choice.** Invalid stage interfaces can escape PIR validation and fail later. Reject numbered built-ins during parsing or verification, or normalize the spelling before uniqueness checks and emission. Recommend rejection in the verifier so constructed modules and parsed text get the same protection. No front-end exposure was established.

<a id="l4"></a>

### L4 · Draw counts silently capped

**Medium** · Missing documentation

**Boundary.** [`spec/lang.md`](../spec/lang.md) §1, Passes, shows `draw` and `instances` without a source upper limit. [`spec/frame.md`](../spec/frame.md) §4 specifies positive `u32` counts. [`src/compiler/checker/passes.puck`](../src/compiler/checker/passes.puck), `count` (75–86), tests `1..=greatest(u32)` then returns at most `greatest(i32)`. `settings` applies this to both counts. [`src/compiler/checker/checker.puck`](../src/compiler/checker/checker.puck) (370–372) serializes those values and [`src/compiler/composer.puck`](../src/compiler/composer.puck) (991) consumes them. The cap affects the actual count as well as the inferred range of the signed shader index.

**Example and consequence.** For `draw 3, instances = 2147483648`, this path emits 2,147,483,647 instances without a range error. An author cannot tell from the declaration how many instances the frame will request. This is a source-to-metadata trace, not a GPU workload.

**Decision.** Recommend rejecting counts beyond an explicitly chosen source limit with a diagnostic. This preserves current index analysis and avoids silent loss. Alternatives are to preserve the entire wire range and change index semantics, or to require saturating semantics, which gives less feedback. See [P11](#p11) for execution limits once a frame has been composed.

<a id="p07"></a>

### P07 · Swapchain image capacity

**Medium** · Missing documentation

**Contract and observation.** [`spec/frame.md`](../spec/frame.md) §1 requires Vulkan 1.3 and the stated device and surface capabilities. [`src/gpu/vulkan/swapchains.puck:14,161–203`](../src/gpu/vulkan/swapchains.puck#L14) limits a chain to eight images, caps the requested count at eight and treats any result other than success from getSwapchainImagesKHR as failure. `card.puck:317–341,457–474` addresses slots with an index masked by 7. A surface returning more than eight images cannot complete this path.

**Consequence and choice.** A compatible device by the published list may still fail to produce a usable chain. Advertise and diagnose the extra limit, or allocate the image resources from the actual count, increasing memory requirements. Recommend a specific diagnostic and a documented limit unless broader support is required.

<a id="p08"></a>

### P08 · Spill statistics are sampled incompletely

**Medium** · Confirmed discrepancy

**Contract and observation.** [`spec/frame.md`](../spec/frame.md) §2 requires refusal on any of four nonzero statistics where statistics are available. [`src/gpu/vulkan/drawing.puck:248–265,407–426,452–458`](../src/gpu/vulkan/drawing.puck#L248) inspects at most four executables and 48 statistics per executable and discards query results. A matching nonzero statistic in position 49 is invisible to the check.

**Consequence and choice.** A pipeline can pass despite a condition requiring FRM02. Read every available entry, with allocation and retry costs, or refuse when the result cannot be inspected completely, potentially rejecting working pipelines. Recommend complete enumeration and a distinct diagnostic for incomplete inspection.

<a id="p09"></a>

### P09 · A near tie in unit64 interpolation can take the opposite arc

**High** · Confirmed discrepancy

**Contract and observation.** [`spec/frame.md`](../spec/frame.md) §3 wraps differences modulo four turns and breaks a two-turn tie toward now. [`spec/arithmetic.md`](../spec/arithmetic.md) §2 defines steps of 2^−62. [`src/compiler/checker/sampling.puck:168–182,203–228,247–256`](../src/compiler/checker/sampling.puck#L168) computes the wrapped integer difference but tests the tie after conversion to float32. With before = −1 and now = 1 + 2^−62, the wrapped difference is −2 + 2^−62. It rounds to −2. The negative starting value then selects +2. At between = 1/4, the displayed coordinate becomes −0.5 instead of approximately −1.5. The two paths differ by a full turn at that instant and by half a turn at 1/8.

**Consequence and choice.** Animation can run in the opposite direction at a boundary. Test the exact two-word difference before conversion, adding integer checks, or define rounding before the tie test and accept the enlarged tie interval. Recommend the exact test with adjacent representable inputs. Only presentation is affected.

<a id="p10"></a>

### P10 · Relative coordinate saturation is partial

**Low** · Confirmed discrepancy

**Contract and observation.** [`spec/frame.md`](../spec/frame.md) §3 requires saturation to fixed64 before converting each difference. [`spec/arithmetic.md`](../spec/arithmetic.md) §2 excludes −2^63 from fixed64. [`src/compiler/checker/sampling.puck:184–201`](../src/compiler/checker/sampling.puck#L184) clamps only the high word on signed overflow and leaves the low word unchanged. Raw (2^63 − 1) minus (−1) produces 0x7FFFFFFF00000000 at conversion, rather than 0x7FFFFFFFFFFFFFFF. The exact reserved minimum does not trigger signed overflow either.

**Consequence and choice.** Intermediate bits differ. The current float32 conversion loses those low bits at that magnitude, so no visible difference was established. Require exact saturation of both words including the reserved endpoint, or explicitly permit results equivalent after conversion with an equivalence proof. Recommend exact saturation unless such a proof justifies the shortcut.

<a id="p11"></a>

### P11 · A composed frame can exceed executor limits

**Medium** · Confirmed discrepancy

**Contract and observation.** [`spec/frame.md`](../spec/frame.md) §4 limits a program to 1–16 passes and descriptor ranges to 128 MiB. [`src/compiler/checker/passes.puck:202–244`](../src/compiler/checker/passes.puck#L202) checks individual dimensions and 32-bit offsets, [`src/compiler/composer.puck:955–1016`](../src/compiler/composer.puck#L955) concatenates passes across instances, and [`src/std/contracts/blueprints.puck:314–331`](../src/std/contracts/blueprints.puck#L314) serializes the total. There is no corresponding aggregate check there. Seventeen one-pass instances produce 17 records. FramePrograms.check in [`src/std/contracts/frameprograms.puck:53–77`](../src/std/contracts/frameprograms.puck#L53) refuses them at prepare. The same reader accepts a zero-pass header, though the composer omits the program in this case. A 4,194,240-element kernel returning eight words per element needs 268,431,360 bytes for both Vulkan slices. [`src/gpu/vulkan/drawing.puck:179–181,529–536`](../src/gpu/vulkan/drawing.puck#L179) refuses this allocation.

**Consequence and choice.** A plan can compose and then lose its picture on preparation. Enforce the limits when composing each target, or make them target-specific runtime capabilities and specify fallback. Recommend early target-specific checks and a matching zero-pass rule in the shared reader. See also budget §4 for GPU accounting.

<a id="p12"></a>

### P12 · Refusing a program also releases the previous scene's input

**Medium** · Ambiguity

**Contract and observation.** [`spec/frame.md`](../spec/frame.md) §§2,5 says to keep drawing the previous program from its own region while awaiting a replacement, and skip draws needing missing fields. On refusal, [`src/node/scenes.puck:107–111`](../src/node/scenes.puck#L107) clears the scene's region. [`src/node/frames.puck:235–252`](../src/node/frames.puck#L235) still passes the previous program to the card. [`src/std/contracts/presentslots.puck:117–120`](../src/std/contracts/presentslots.puck#L117) returns no snapshot for a null region. [`src/gpu/vulkan/drawing.puck:602–637`](../src/gpu/vulkan/drawing.puck#L602) skips dependent draws and entire snapshot-dependent compute chains. A previous scene with only snapshot-dependent draws can thus show only its clear color.

**Consequence and choice.** A player can lose the previous picture even while the old program remains selected. Retain the old region until replacement with an explicit lifetime cost, preserve a final snapshot, or specify the current limited fallback. Recommend retaining a bounded final snapshot if visual continuity is required, otherwise explicitly distinguish pending from refused replacements.

<a id="p13"></a>

### P13 · The first missing image does not incur the 16 ms delay

**Low** · Confirmed discrepancy

**Contract and observation.** [`spec/frame.md`](../spec/frame.md) §6 requires 16 ms after an unsuccessful attempt without a clock. [`src/gpu/vulkan/card.puck:241–259`](../src/gpu/vulkan/card.puck#L241) calls Pacer.no_image then waits only for tries > 1. [`src/gpu/vulkan/pacer.puck:94–109`](../src/gpu/vulkan/pacer.puck#L94) increments tries and clears it after presentation. After a resize the first miss is retried immediately.

**Consequence and choice.** This changes responsiveness and retry pacing. Delay every miss for a simple rule, or allow one immediate retry to use a rebuilt swapchain. Recommend explicitly allowing that retry.

<a id="p14"></a>

### P14 · Fixed frame runs do not collect the last two GPU samples

**Medium** · Confirmed discrepancy

**Contract and observation.** [`spec/frame.md`](../spec/frame.md) §7 promises timings for a fixed frame run with timestamp support. [`src/gpu/vulkan/card.puck:285–286`](../src/gpu/vulkan/card.puck#L285) collects queries on slot reuse. [`src/gpu/vulkan/passtimes.puck:85–112,120–131`](../src/gpu/vulkan/passtimes.puck#L85) emits no report without collected samples. [`src/node/frames.puck:241–256,268–279`](../src/node/frames.puck#L241) returns early on the first frame and reports on completion before shutdown. `card.puck:121–158` drains without reading final queries. A two-frame run on a healthy queue with two slots has no slot reuse and no pass timings. A three-frame run can report just one.

**Consequence and choice.** Small measurements can be absent and the final frames excluded. Collect pending queries after a successful drain and report the actual sample count, or explicitly define a delayed sample window that omits in-flight frames. Recommend final collection for fixed runs and a separate periodic sampling policy for interactive runs.

<a id="p23"></a>

### P23 · A missing web snapshot can expose a previous kernel result

**High** · Confirmed discrepancy

**Contract and observation.** [`spec/frame.md`](../spec/frame.md) §4 requires skipping a snapshot-dependent compute chain and its draws when no snapshot matches. [`spec/web.md`](../spec/web.md) §6 uses the same frame program. [`src/gpu/web/card.puck:211–245`](../src/gpu/web/card.puck#L211) filters each pass only by its own shown field. [`src/stub/web/card.js:164–197`](../src/stub/web/card.js#L164) submits the remaining commands against existing program buffers. A kernel reading shown(x) can be skipped while a draw reading only the kernel output still runs. src/compiler/checker/{snapshot_reads:420–444,checker:374–385,shading:86–108}.puck and [`src/compiler/composer.puck:993`](../src/compiler/composer.puck#L993) permit this within one module. Reads count per pass. A computed-only consumer reads push.work without importing the producer's snapshot and gets shown=none. See cases/{sampled,computed}.puck for each side of this pattern. [`src/gpu/vulkan/drawing.puck:602–637`](../src/gpu/vulkan/drawing.puck#L602) gates the whole chain.

**Consequence and choice.** A browser may display stale data where Vulkan skips the draw. Use the same conservative gate on both, or track transitive pass dependencies so only affected passes are skipped at additional metadata cost. Recommend the shared gate and a missing-snapshot producer/consumer case.

[Back to index](#index-by-subject)

## Browser runtime

<a id="p15"></a>

### P15 · The web version does not cover the whole deployment

**Medium** · Confirmed discrepancy

**Contract and observation.** [`spec/web.md`](../spec/web.md) §1 calls version the digest of everything served. [`src/puckc/webpages.puck:90–136`](../src/puckc/webpages.puck#L90) hashes only the concatenation of compiler, launcher, worlds and sources, before plays and play bundles are produced. [`src/stub/web/page.js:537–551,609–612`](../src/stub/web/page.js#L537) uses this value to invalidate compiler outputs and decide whether saved worlds need an author build. A change limited to `card.js` leaves version untouched.

**Consequence and choice.** A host cannot use version to identify all deployed files. Define a complete manifest digest with explicit boundaries and self-exclusion, or specify the four-part key as compiler cache identity. Recommend an explicit cache key plus independent deployment identity if needed.

<a id="p16"></a>

### P16 · Wait results differ between the page, helpers and the OS wrapper

**Medium** · Confirmed discrepancy

**Contract and observation.** [`spec/web.md`](../spec/web.md) §§3,5 requires helper memory.atomic.wait32 and a page.wait result of 1 on mismatch. [`src/stub/web/system.js:295–320,465,581–584`](../src/stub/web/system.js#L295) ignores expected on the cooperative path and uses JavaScript Atomics.wait for helpers, folding a not-equal result into 0. [`src/stub/web/os.puck:537–540`](../src/stub/web/os.puck#L537) prechecks expected but maps nonzero results of the import to timeout. [`src/stub/team.puck:394–426`](../src/stub/team.puck#L394) rechecks the word. A change between the helper precheck and wait is reported as a wake.

**Consequence and choice.** A replacement host following the published code 1 gets a timeout at the wrapper. Preserve the three statuses end to end and specify the required atomic comparison independently of the instruction, or document weaker wake semantics and require callers to recheck. Recommend preserving statuses and keeping the caller recheck. See [P32](#p32) for the corresponding native boundary.

<a id="p17"></a>

### P17 · Browser image capacity across generations

**Medium** · Missing documentation

**Contract and observation.** [`spec/web.md`](../spec/web.md) §4 describes imports by slot without giving a resident image limit. [`src/stub/web/launcher/map.puck:39,67–77,123–130`](../src/stub/web/launcher/map.puck#L39) allocates one of 4,096 shared rows for each mapped entry and returns .full if none is free. Existing mappings use the same table. With 4,095 rows occupied, a new plan needing two rows can fail even if the page has enough memory for its code. The distinct requirement that imports be acyclic is already stated in [`spec/plan.md`](../spec/plan.md) §§2 and 7. See [`src/node/plans.puck:523–545`](../src/node/plans.puck#L523) and the web installation order at [`src/stub/web/launcher/map.puck:163–185`](../src/stub/web/launcher/map.puck#L163).

**Consequence and choice.** A plan can fit in isolation but fail while a previous generation remains resident. Document the current host capacity and account for simultaneous generations during admission, or grow the table and update the shared interface at additional memory and synchronization cost. Recommend explicit admission accounting and a diagnostic that distinguishes exhausted rows from an invalid import graph.

<a id="p18"></a>

### P18 · No WebGPU can mean headless success or NOD36

**Medium** · Confirmed discrepancy

**Contract and observation.** [`spec/web.md`](../spec/web.md) §6 says a missing WebGPU stops the node with NOD36. [`src/stub/web/page.js:406–431,554–576`](../src/stub/web/page.js#L406) reports the problem, supplies begin = 2 or requests --headless. [`src/gpu/web/card.puck:86–103`](../src/gpu/web/card.puck#L86) treats 2 as successful blind mode and only fails on 0 or missing lookup. [`src/node/frames.puck:214–217`](../src/node/frames.puck#L214) skips draws. A failed adapter request reaches this fallback.

**Consequence and choice.** A caller expecting a failed run can instead advance simulation without a picture. Require explicit headless selection or define automatic fallback and report it to the caller. Recommend requiring explicit opt-in for an interactive run and preserving 2 for deliberately headless callers.

<a id="p24"></a>

### P24 · Web helper cancellation cannot match the native timeout

**Medium** · Missing documentation

**Contract and observation.** [`spec/abi.md`](../spec/abi.md) §8 requires interrupting later speculative work after 50 µs and specifies native mechanisms. [`spec/web.md`](../spec/web.md) §3 reuses helpers without stating a cancellation alternative. [`src/stub/team.puck:303–344,353–382`](../src/stub/team.puck#L303) attempts interruption, but [`src/stub/web/os.puck:449–450`](../src/stub/web/os.puck#L449) implements stop as a no-op. A later range that enters a very long loop can continue after a preceding range exits.

**Consequence and choice.** Joining can delay the browser tick even when sequential evaluation skips the work. Add cooperative cancellation points or decline speculative execution on web where termination cannot be bounded. Recommend the latter until a portable cancellation mechanism exists. No browser stall was induced.

<a id="p25"></a>

### P25 · Web host return type and overwrite boundaries

**Low** · Missing documentation

**Contract and observation.** [`spec/web.md`](../spec/web.md) §5 omits a return type for send_datagrams although [`src/stub/web/launcher/pictures.puck:24–25,50–51`](../src/stub/web/launcher/pictures.puck#L24) and [`src/os/web/datagramsockets.puck:6–23`](../src/os/web/datagramsockets.puck#L6) use u32. [`src/stub/web/page.js:343–360`](../src/stub/web/page.js#L343) returns 0 before the socket opens and 1 when the batch is handed off. The same section calls mode 3 overwrite but does not define truncation. [`src/stub/web/system.js:77–93,541–557`](../src/stub/web/system.js#L77) writes from position zero and retains the larger length. Replacing ABC with X leaves XBC, matching the non-truncating native opens in src/stub/{linux/os:169,win/os:288}.puck.

**Consequence and choice.** Independent hosts may use incompatible signatures or discard file tails. Specify the existing result and non-truncating behavior, or change all adapters and callers together to require full replacement and a defined delivery status. Recommend specifying the result as local acceptance only and making truncation a separate operation.

[Back to index](#index-by-subject)

## Credentials, jobs and cloud storage

<a id="i1"></a>

### I1 · A job limit is not an end-to-end deadline

**High** · Confirmed discrepancy

[`spec/identity.md`](../spec/identity.md) §2 bounds all work with `Jobs.limit`. [`src/std/net/jobs.puck:272–280`](../src/std/net/jobs.puck#L272) sets an absolute deadline. [`src/std/net/httprequests.puck:55–70,196–205`](../src/std/net/httprequests.puck#L55) checks time at send and retry, but [`src/std/net/http.puck:33–34,140–166,251–260`](../src/std/net/http.puck#L33) gives connection setup its own timeout and starts a fresh idle timer for each operation. On the native path, a one-second job can start a 30-second connection attempt. The initial clamp on idle time is not recalculated on every read (`httprequests.puck:59–61,91–105`). A sequence of reads can also run past the limit, delaying cancellation and occupying a worker. Propagate the absolute deadline through blocking calls, or recast this as an admission check with separate I/O limits. Recommend the former and tests with a simulated clock for both connect and repeated reads.

<a id="i2"></a>

### I2 · Cache identity differs from grant scope

**Medium** · Confirmed discrepancy

[`spec/identity.md`](../spec/identity.md) §1 includes origin and claims in a single Want. [`src/std/net/credentials.puck:85–100,120–128`](../src/std/net/credentials.puck#L85) derives the ordinary cache name from credential name/key, scope, region, tenant and an empty extra field. Origin and claims aren't inputs. Two Wants differing only in origin therefore name one row. The per-request origin check remains separate (416–434). A claims challenge can also force a refresh ([`src/azure/entra.puck:622–628`](../src/azure/entra.puck#L622)). The caller cannot infer distinct cache entries from distinct Wants. Choose exact Want partitioning (more acquisition and storage) or define provider-specific sharing with a separate destination check. Recommend explicit partitioning by default, and documented exceptions only if a provider needs them.

<a id="i3"></a>

### I3 · The validity margin depends on the acquisition path

**Medium** · Confirmed discrepancy

[`spec/identity.md`](../spec/identity.md) §1 disallows a grant with less than 30 seconds left. [`src/std/net/credentials.puck:138–175`](../src/std/net/credentials.puck#L138) requires strictly more than 30 seconds for cached reuse and fallback. Lines 188–208 check presence and compute refresh time for a fresh grant without that cutoff. The fixed provider at 649–664 accepts an unexpired grant with 20 seconds remaining. A job can start with less lifetime than expected. Apply one inclusive minimum to every path, or define a margin for cache reuse alone and separate provider validity rules. Recommend the stated common minimum, with cases for 29, 30 and 31 seconds and no expiry.

<a id="i4"></a>

### I4 · Chains can remember one member

**Medium** · Ambiguity

[`spec/identity.md`](../spec/identity.md) §1 says chains try members in order. [`src/std/net/credentials.puck:549–595`](../src/std/net/credentials.puck#L549) can remember the successful member, later asking only that member, and searches at most 64 initially. Both usual chains request this behavior ([`src/azure/azure_chains.puck:311`](../src/azure/azure_chains.puck#L311), [`src/aws/aws_credentials.puck:1427`](../src/aws/aws_credentials.puck#L1427)). If the second member worked before, making the first available may have no effect on the next lookup. Require a fresh search for predictable precedence, or specify both modes for lower lookup cost. Recommend naming the modes, defining when selection resets and rejecting oversized chains at creation.

<a id="i5"></a>

### I5 · Request options differ by platform

**Medium** · Confirmed discrepancy

[`spec/identity.md`](../spec/identity.md) §2 gives a default agent and a proxy rule for every host outside NO_PROXY. [`src/std/net/httprequests.puck:62–68,109–114`](../src/std/net/httprequests.puck#L62) omits agent injection and environment discovery on a page, skips discovery for pinned requests and prioritizes lowercase settings. [`src/std/net/http.puck:251–256,286`](../src/std/net/http.puck#L251) tunnels only nonlocal HTTPS destinations and delegates page traffic to fetch ([`src/net/web/net.js:42`](../src/net/web/net.js#L42)). A page and a native program need not send the same headers or follow the same route. Specify native and browser responsibilities separately or require a single transport policy and refuse unsupported configurations. Recommend explicit platform scopes and precedence rules.

<a id="i6"></a>

### I6 · Multipart size is configurable

**Low** · Missing documentation

[`spec/identity.md`](../spec/identity.md) §3 presents 8 MiB as the part size. [`src/std/net/storage.puck:53–61,248–286,452–454,480–525`](../src/std/net/storage.puck#L53) has a configurable threshold, a 5 MiB minimum, automatic growth to bound part count and configurable concurrency. With 16 MiB requested, a 9 MiB buffer takes the single-upload path. A caller predicting request count or memory from the spec alone will be wrong. Define these as caller controls with stated constraints, or require fixed sizes and sacrifice flexibility. Recommend documenting defaults separately from guarantees, with equality and large-object cases.

<a id="i7"></a>

### I7 · Challenge and transport retries use separate counters

**Medium** · Ambiguity

[`spec/identity.md`](../spec/identity.md) §§1–2 allow up to two further requests after a recognized refusal and also give a transport attempt limit. [`src/std/net/credentials.puck:474–495`](../src/std/net/credentials.puck#L474) increments a separate challenge counter without advancing the transport counter. See [`src/std/net/httprequests.puck:196–205`](../src/std/net/httprequests.puck#L196) for the transport budget. A handled 401 followed by two retryable 503s can lead to a third send after the refusal. A caller can underestimate latency or request count. A single hard cap simplifies budgeting but leaves fewer recovery opportunities. Recommend specifying both counters and an overall maximum per configuration.

[Back to index](#index-by-subject)

## JSON

<a id="j1"></a>

### J1 · Duplicate handling and cost depend on the destination

**Medium** · Confirmed discrepancy

[`spec/json.md`](../spec/json.md) Input syntax and validation and Limits promise last-wins with repeated_names and bounded work per input name. [`src/compiler/checker/derived.puck:677–698`](../src/compiler/checker/derived.puck#L677) emits a linear scan over all previous Json.Entry values and unconditionally calls `again` on a match ([`src/std/text/json.puck:1987–1989`](../src/std/text/json.puck#L1987)). Structs and maps test the option (derived:729,943). The tree example at [`src/std/text/jsontrees.puck:564–578`](../src/std/text/jsontrees.puck#L564) looks up the last value. Thus {"a":1,"a":2} with the option succeeds for a tree and fails for a list of entries. For n distinct names that list makes n(n−1)/2 comparisons. In the opposite direction, unknown members skipped by `json.puck:1995–1997` use syntax-only pass. Define duplicate semantics for each representation or implement uniform checking with a name index and an explicit memory bound. Recommend consistent last-wins for typed destinations and an explicit syntax-only exception for skipped subtrees if desired.

<a id="j2"></a>

### J2 · Canonical integer acceptance is not a 17-digit limit

**Medium** · Confirmed discrepancy

[`spec/json.md`](../spec/json.md) Output formats rejects integers with more than 17 digits. [`src/std/text/json.puck:1302–1305,1353–1367`](../src/std/text/json.puck#L1302) compares normalized decimal forms when the short fractional shortcut does not apply. 100000000000000000 is 18 digits but exactly representable in binary64 and unchanged after decimal normalization. The source check accepts it. By contrast the existing example at 1490–1493 rejects 9007199254740993. Consumers following a hard digit cap can disagree about valid signed documents. Choose an explicit length policy or require an exact numeric round trip. Recommend defining representability and spelling separately, and testing powers of ten plus adjacent integers.

<a id="j3"></a>

### J3 · Raw values fail canonical output

**Medium** · Missing documentation

[`spec/json.md`](../spec/json.md) Types lists Json.Value as any checked value and describes preservation, with no canonical exception. The generated writer calls put_value ([`src/compiler/checker/derived.puck:1043`](../src/compiler/checker/derived.puck#L1043)). [`src/std/text/json.puck:2126–2130`](../src/std/text/json.puck#L2126) sets `.kind` whenever canonical mode is active, even for a raw `1`. A request ID that can be echoed normally can therefore prevent signing. Specify the exclusion and the parsed-tree alternative, or parse and canonicalize raw subtrees automatically at extra cost. Recommend explicit rejection, so callers choose the validation and allocation policy.

<a id="j4"></a>

### J4 · Tree writing uses bounded recursion

**Low** · Confirmed discrepancy

[`spec/json.md`](../spec/json.md) Limits rules out recursion across these APIs. [`src/std/text/jsontrees.puck:484–533`](../src/std/text/jsontrees.puck#L484) calls put recursively on a nested element, with depth bounded by Json.deepest + 1. Even `[[1]]` uses nested calls. This matters when budgeting stack for deeply nested documents. Limit the guarantee to iterative parsing and specify the tree writer's bound, or use an explicit stack for output. Recommend documenting the distinct stack requirements if accepted.

<a id="j5"></a>

### J5 · Canonical output can take cubic work

**Low** · Missing documentation

[`spec/json.md`](../spec/json.md), Limits, says canonical output compares each name with every other name. It omits how often this happens. For entry lists and integer-keyed maps the generated writer requests each rank separately ([`src/compiler/checker/derived.puck:1161–1166,1213–1224`](../src/compiler/checker/derived.puck#L1161)). [`src/std/text/json.puck:2187–2217`](../src/std/text/json.puck#L2187) scans candidates from the start for each rank, comparing each candidate to all entries. With n distinct names the inner loop runs n²(n + 1)/2 times. At 100 names that's 505,000 iterations before accounting for name length.

A caller assuming one all-pairs pass could substantially underestimate cost. Recommend documenting the cost and considering a search for the next greater name on each pass, trading more complex duplicate detection for quadratic work. A sorted index can be faster but requires storage and a defined allocation failure path.

[Back to index](#index-by-subject)

## Guides, examples and reference data

<a id="d1"></a>

### D1 · A 600-tick wait report may be obsolete

**Low** · Suspected issue

**Contract and evidence.** [`spec/author.md`](../spec/author.md), “Mend a world that stopped”, says a script still waiting after 600 ticks can appear in the end report. [`src/puckc/why.puck:276–311`](../src/puckc/why.puck#L276) and [`src/compiler/located.puck:588–619`](../src/compiler/located.puck#L588) can identify the current wait. The stop and reporting paths in `why.puck:567–630,691–836` and [`src/node/scheduler.puck:2291–2333,3164–3208`](../src/node/scheduler.puck#L2291) do not establish that threshold. The 600 in [`src/puckc/ticked.puck:23`](../src/puckc/ticked.puck#L23) belongs to cost estimation. No reporting owner found.

**Impact and decision.** A programmer diagnosing a false condition at tick 601 might wait for a diagnostic that never appears. Identify a producer and a case if the report is supported. Otherwise recommend directing readers to inspect the wait explicitly. That removes a useful reminder if an external reporter exists, so check it first.

<a id="d2"></a>

### D2 · Diagnostic punctuation is not generally tested by Cases

**Low** · Confirmed discrepancy

**Contract and evidence.** [`spec/words.md`](../spec/words.md), “Compiler diagnostics”, attributes checks for line breaks and final periods to Cases. [`src/puckc/cases.puck:224–285`](../src/puckc/cases.puck#L224) checks location, code, trust and optional text fragments. The sentence checks in [`src/compiler/said.puck:699–715`](../src/compiler/said.puck#L699) apply to explanations of rules. A refusal matching a code alone can still pass with an unwanted period.

**Impact and decision.** Contributors can introduce inconsistent messages despite passing cases. Recommend enforcing the style for the primary message at a shared validation point. Alternatively describe the punctuation rule as a manual review requirement, with less tooling and no automated coverage.

<a id="d3"></a>

### D3 · The first sentence can cross a source line

**Low** · Confirmed discrepancy

**Contract and evidence.** [`spec/words.md`](../spec/words.md), “Comments”, limits a listing to the first sentence of the first line. [`src/compiler/documents.puck:77–114`](../src/compiler/documents.puck#L77) joins consecutive ordinary lines before finding a newline or a period followed by a space. See [`src/puckc/answers.puck:158–159`](../src/puckc/answers.puck#L158), `asking.puck:487` and `referring.puck:536–540,759–798`. With `/// Returns the time` followed by `/// in ticks. Other details.`, the summary includes the unit.

**Impact and decision.** Source wrapping affects what authors expect users to see. Recommend specifying the first logical sentence and documenting the separators. Enforcing a physical line instead gives authors a fixed cutoff but can truncate existing descriptions.

<a id="d4"></a>

### D4 · The recorded checksum does not identify the vector file

**Medium** · Confirmed discrepancy

**Contract and evidence.** [`spec/vectors/xxh3-128/provenance.txt:10`](../spec/vectors/xxh3-128/provenance.txt#L10) gives SHA-256 `e31f25834de3744e9071985ee6d0f21ee6e8249b5a10d0fd0d724b964a928f34` for the local file. The LF checkout of `values.txt` hashes to `dc06a42936c8cda9d8f0fa3ea10b3633417d1f91b399d99b500c53af40a575d8`. All 377 ordered lengths, eight individual results and the SHA-384 of the concatenated binary results agree with [`src/std/hashing/xxh128.puck:402–487`](../src/std/hashing/xxh128.puck#L402). This comparison does not establish how the text changed or authenticate the upstream source.

**Impact and decision.** A byte-for-byte provenance check fails even though the embedded expectations agree. Recommend independently re-establishing the source and transformation before updating the local checksum. Restoring a verified matching historical file would preserve the old chain of evidence but might undo later formatting or content changes.

<a id="d5"></a>

### D5 · The state table describes a run limit as a per-world tick count

**Low** · Confirmed discrepancy

**Contract and evidence.** [`spec/states.txt:1,14`](../spec/states.txt#L1) says 36,000 ticks per world and records 18,000 for tide. [`src/puckc/outcomes.puck:18–25`](../src/puckc/outcomes.puck#L18) requests 36,000 ticks with seed 7. [`src/node/scheduler.puck:3164–3180`](../src/node/scheduler.puck#L3164) stops the run at the first qualifying world to reach the limit. At 60 Hz and 30 Hz ([`worlds/harbor/boats.puck:61`](../worlds/harbor/boats.puck#L61), `tide.puck:41`), 36,000 and 18,000 ticks both span 600 seconds.

**Impact and decision.** A reproducer that forces tide to 36,000 ticks compares different instants. Recommend labeling the run limit in the producer and the record together after W17. Making each world finish the same tick count would change elapsed simulation time, interactions and the reference hashes.

<a id="d6"></a>

### D6 · Stored timing keys and measurement methods are incompatible

**Medium** · Confirmed discrepancy

**Contract and evidence.** [`spec/times.txt:1–115`](../spec/times.txt#L1) records 16 jobs with seven stages, one warmup, seven measurements and a session versus build-cache comparison. [`src/puckc/timing.puck:22–25,36–85,119–231,256–346`](../src/puckc/timing.puck#L22) uses read, check, make, compose and total, seven rounds without the stated separate warmup, and compares original and edited builds under follow. For the 20 jobs selected in this checkout, just 32 of 112 old job/stage keys correspond. If all jobs finish, 80 old keys disappear and 68 new keys lack a baseline.

**Impact and decision.** Even without a slowdown the comparison can return 1. A legacy reader could retain historical reporting but cannot make unlike measurements comparable. Recommend choosing the intended methodology and authorizing a fresh baseline separately, with a schema version. No timings were run.

<a id="d7"></a>

### D7 · Ownership of the measured-error checks is unclear

**Low** · Suspected issue

**Contract and evidence.** [`spec/best.txt:9–22`](../spec/best.txt#L9) and [`spec/loops.txt:6–8`](../spec/loops.txt#L6) refer to error limits enforced by `prices/measured` and `x86/model`. The price models are in [`src/compiler/cores.puck:155–219,645–738`](../src/compiler/cores.puck#L155) and `pipelines.puck:847,1190,1323`. The workloads in [`spec/best.puck`](../spec/best.puck) and the commands in [`src/puckc/prices.puck:26–170`](../src/puckc/prices.puck#L26) and `measuring.puck` do not identify a current consumer of these two records. The local price comparison reads `prices.txt`. The original probes are unavailable here.

**Impact and decision.** A passing price comparison alone cannot demonstrate that the stated mean error limits hold. Recommend identifying the external check, inputs and invocation if it exists. Otherwise label the claims historical and define a reproducible comparison separately. That costs maintenance but gives contributors a testable criterion.

[Back to index](#index-by-subject)
