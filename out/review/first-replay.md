# Challenge of the audit: first-replay

Paths are relative to the checkout. "Original" is `git show 3df08eb335:spec/<file>`. `src/` is identical to that commit.

### W25 · Late fallback can bypass coordinated rollback
- Verdict: upheld
- Confidence: high
- Severity: High -> Medium
- Sources: original `spec/input.md:97-104`, `src/node/scheduler.puck:2687-2734`, `3486-3530`, `4306-4376`, `4567-4574`, `src/node/scheduler.puck:3464-3467`
- Reasoning: §4 has other worlds go back one save when one falls back. `agree` skips a world with `until != 0` in an uncounted run (4315-4316), sets `agreed` once (4373) and is never called again (4568). A retry that then finds damage sets `older = 1` and starts the world alone.
  The comments at 2688 and 4314 show that not delaying the others is deliberate. They do not mention a later fallback, so they do not disprove the finding. No earlier check in the launcher finds the damage. Keyed worlds that wake late do have a repair for the related case (3464-3467).
  Severity falls because one checkpoint must be first held and then damaged, and a peer must have exchanged something with it in the last save interval (60 s, line 336). The contract also accepts logged mismatches ("Where that is not enough, log the mismatch and continue"), and `start_boot` logs this one (2727-2731).
- Recommendation: the audit's direction is right but broader than needed. In `agree`, also wait for a retrying world that can still fall back (`older == 0` and a nonzero `boot_saves[1]`). Others can join late as now. Deferring the world to a later launch is worse, because its peers would be further ahead by then.

### W04 / L1 · World data across runs and missing replay dependencies
- Verdict: partially upheld
- Confidence: high
- Severity: High -> High for missing data on replay, Low for lifetime (L1)
- Sources: original `spec/lang.md:1066-1069`, original `spec/input.md:43`, `src/node/scheduler.puck:1529-1592`, `1934-1941`, `2081-2082`, `src/stub/replays.puck:54-93`, `src/stub/stub.puck:457-479`, `src/puckc/running.puck:1141-1185`, `src/puckc/README.md:343-347`
- Reasoning: Availability on replay stands. Only the digests of the current `data` file are opened. A recorded digest that is not among them gives an empty view (1578-1580) with no refusal and no log line, so state differs while the chain input matches. An ordinary change of `--data` after recording is enough.
  This is better classed as a confirmed discrepancy, since the contract does say that a replay needs the same bytes.
  The claim about live resume falls. `put_data` compares the given digest with state on every live tick and routes a new digest, or zero if the data is gone. That route is recorded, so no digest stays unresolved.
  L1 is mostly settled by the original: data has a route "later in a tick where it changed". Only "the same on every tick" in lang.md is loose.
- Recommendation: on replay only, open each nonzero recorded digest with the `host.object` call that `open_all_data` already uses, and refuse if it is missing. Include digests held in a `--from` checkpoint. Do not pin data for a world's lifetime: `--find` puts the peer's current address into `--text` data, which must be able to change between runs. For L1, say "the same on every tick of a run".

### W26 · Replay skips tick-number checks across a switch
- Verdict: upheld
- Confidence: high
- Severity: High -> Low
- Sources: `src/stub/replays.puck:118-135`, `src/node/inputs.puck:138-144`, `290-313`, `src/node/scheduler.puck:1933-1941`, `1970`, `3563-3568`, `src/compiler/replays.puck:394-419`, original `spec/input.md:48`, `69`
- Reasoning: The walk skips the eight number bytes, `Inputs.recorded` stops before the first scheduled switch, and `seal` writes its own number before `check` compares it. Records after a switch or before a checkpoint are therefore never compared. The comment at 3565 ("each is checked as it is sealed") is true of the lists only. A reserved flag bit does give `INP21` instead of `INP02`.
  The intent is clear: `puckc why` refuses the same file ("out of sequence").
  Severity falls because the node writes contiguous numbers and a recording is named by its hash, so only a file made wrongly by hand or by another tool gets here. It plays by position and yields exactly the states and chain of the correctly numbered file. Determinism, resources and other worlds are unaffected.
- Recommendation: the audit's is right and small. Compare the number with a counter in `walk`, and return a separate result for reserved bits. No check at the point of use is needed.

### W05 · Duplicate questions can pass replay validation
- Verdict: upheld
- Confidence: high
- Severity: High -> Low
- Sources: `src/node/inputs.puck:96-118`, `src/node/plans.puck:766-774`, `1041-1059`, `src/node/scheduler.puck:1788-1801`, original `spec/input.md:36-37`
- Reasoning: The askers before and the answers after are checked for order and uniqueness, and the questions for neither. Numbers 8 and 9 for one immediate row both satisfy `number > last`, so the function runs twice in one tick. An equal number is suppressed once there is an answer. A running script blocks the second (1049). The example is correct.
  The live node cannot produce this: `waiting` yields at most one pick for each row. Only a fabricated recording can.
  Such a file can already carry any command or question, so the duplicate gives it no new power. The replay stays deterministic.
- Recommendation: reject duplicates as the audit says. Since questions stay in decision order, a rescan of the earlier entries of the same list needs no scratch memory, but is quadratic. A bit for each row is the bounded alternative.

### W08 · Restore accepts nonzero padding in a pool header
- Verdict: upheld
- Confidence: high
- Severity: High -> Low
- Sources: `src/std/contracts/measures.puck:117-128`, `src/std/contracts/layouts.puck:130-134`, `636-648`, `687-711`, `src/node/scheduler.puck:3688-3703`, `2581`, original `spec/layout.md:44-48`, `156-158`, `214-223`
- Reasoning: For one slot the parts are occupancy 0-7, generation 8-11, number 16-23, and `covered` jumps to 24. Every odd slot count has the same four-byte gap.
  Settled by a run of the compiler on a probe (`/tmp/claude-0/s/429730330332/scratchpad/probe-replay/probe.puck`, `check`, all examples pass): for a struct with a one-slot `u32` pool, `Layouts.holds` accepts a 1 at byte 12 or 15 and rejects one at 1, 24 or 28.
  Severity falls because restore also needs the snapshot's SHA-256 name and the saved state hash to match, so ordinary damage is caught. Only a crafted save, or a node or migration that already wrote those bytes, gets through. I know of no such writer but did not search every migration path.
- Recommendation: the audit's is right. Test the bytes from `ages(slots) + 4 * slots` to `numbered(slots)` in `peopled`, with result `.padding`. That covers genesis, restore, migration and `puckc why` at once.

### W15 · Replay can send datagrams
- Verdict: upheld
- Confidence: high
- Severity: High -> Medium
- Sources: original `spec/input.md:505-512`, `src/stub/stub.puck:111-150`, `src/node/scheduler.puck:1936-1949`, `2148-2187`, `2827-2858`, `src/os/linux/datagramsockets.puck:21-64`, `src/os/win/datagramsockets.puck:25-74`, `src/puckc/running.puck:1021-1030`
- Reasoning: The contract says that a replay sends none. `stage_of` tests `counted()` and `networked()` but not `w.recording`, and `settle_patterns` puts a replay in front when no live standalone world has devices. The replay then binds the recorded port and repeats its sends. Nothing in the launcher refuses `--network` with `--play`.
  Severity falls because it needs both flags given explicitly to the launcher, no `--ticks` and no live standalone world. `puckc run` does not pass `--play` to it. State and chain are unaffected.
- Recommendation: one condition is enough: in `stage_of`, send only if `w.recording` is zero. This suppresses the bind too, since `send` is what opens the port, and leaves live worlds their network. Refusing the pair of flags is not needed.

### W16 · Who validates authority transfer?
- Verdict: partially upheld
- Confidence: high
- Severity: High -> Low
- Sources: original `spec/input.md:72-85`, `src/channel/papers.puck:150-171`, `src/channel/channel.puck:217-243`, `src/node/scheduler.puck:3540-3611`
- Reasoning: It stands that the text never names who verifies the chain of leases, and that the signer checks only tag and length. A body of epoch 0 from tick 2 gets signed.
  High falls: a search of `src`, `spec`, `cases`, `tests` and `tools` finds the signer and no reader of a lease, so no authority passes by one here. §4 says so plainly: "The channel tool signs leases. Local resume uses only the checkpoint." A signature proves only who signed. The rules for owner and previous holder are for whoever receives a lease. This is missing documentation about an unused format, not a present risk to authority.
- Recommendation: one sentence is enough: nothing in this repository verifies leases, and a receiver must check signer, epoch, tick, checkpoint and previous lease back to the owner. The alternative that fits the repository's rule against speculative plans is to remove the lease until something reads it. A verifier now would be premature.

### W17 · Which worlds count toward a fixed run?
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: original `spec/input.md:118`, original `spec/abi.md:118`, `spec/abi.md:193`, `src/node/scheduler.puck:958-961`, `3165-3181`, `src/std/contracts/identities.puck:124-125`
- Reasoning: The text says "the first world" and the boot record says "ticks the fastest world takes". The code counts from the resume and excludes worlds that a question started, unless they play a recording. A child at 120 Hz under a parent at 60 Hz can pass the count while the run goes on.
  No later guarantee makes the two agree. The effect is limited to where a trial or benchmark run stops. The stopping point is the same on every run, and no saved or live play depends on it.
- Recommendation: keep the code and correct the text, as the audit recommends: standalone worlds and replays count, by ticks since the start or resume. The audit misses the second place, `spec/abi.md:193`, which must change with it.

### W18 · Counted runs admit custom seats
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: original `spec/input.md:360`, `src/node/scheduler.puck:735-739`, `src/node/seats.puck:27-35`, `src/node/refusals.puck:78`, `src/puckc/running.puck:760-762`, `cases/written-zeros.puck`
- Reasoning: "Only recordings admit other seat types" conflicts with the code, which also skips the check when `--ticks` is given. The question whether this is intended is answered beside the code: "neither a recording nor a headless run of so many ticks has any" devices. `puckc run --ticks` sets `headless`.
  Such a seat gets zeros, and every seat must accept zeros (layout §8). The defect is in the sentence and the diagnostic. The consequence is an author who sees `NOD03` only on the first real run.
- Recommendation: correct the sentence and the `NOD03` text to name counted runs. No decision is open. Enforcing the check everywhere would break trials of worlds such as `cases/written-zeros.puck` for no gain.

### W21 · Socket ownership when the front world changes
- Verdict: upheld
- Confidence: medium
- Severity: Medium -> Low
- Sources: original `spec/input.md:505-512`, `src/node/stages.puck:27-29`, `src/node/scheduler.puck:1298-1302`, `1946-1959`, `2159`, `2182-2185`, `src/os/linux/datagramsockets.puck:21-39`, `66-91`, `src/os/win/datagramsockets.puck:25-50`
- Reasoning: One socket serves the node. A new front world receives before its first send, so it can take what was queued for the port of the previous one. Without an export, `send` is not called and the old port stays bound. Also, `receive` empties the socket even if the new front world has no `Datagrams.Batch` seat, so those messages are lost.
  Port 0 and a failed bind do suppress output. Counted runs never open a socket.
  Severity falls because it needs several worlds, a change of the front world and networking. The contract calls datagrams untrusted and lossy, so a stray or lost one is within what a world must handle. The change of front was read in the source, not run.
- Recommendation: simpler than a contract for shared endpoints: the port belongs to the front world. Keep the world's index beside the socket, close it when another world is in front or the export is missing, and say in §9 that port 0 means no networking. Lost replies are already allowed.

## Totals

| Verdict | Count | Findings |
|---|---:|---|
| upheld | 8 | W25, W26, W05, W08, W15, W17, W18, W21 |
| partially upheld | 2 | W04 / L1, W16 |
| overturned | 0 | |
| duplicate | 0 | |
| unresolved | 0 | |

Severity: of seven High, one stays High (W04, availability only), two become Medium (W25, W15) and four become Low (W26, W05, W08, W16). The three Medium become Low (W17, W18, W21).

## Notes for the consolidator

- W26, W05 and W08 have one shape: a validator misses input that the engine itself never writes and that needs a fabricated file. The defects are real and cheap to fix, but they are no threat to determinism. They need no owner decision, only a commit with a case each.
- W15 and W21 meet in `stage_of` and `seal`. One change (the socket belongs to a live front world) settles both.
- W17 also touches `spec/abi.md:193` ("ticks the fastest world takes"). The audit does not cite it.
- Not in the audit: `puckc why` (`src/compiler/replays.puck:428-440`) reads the failure and switch bits and ignores reserved flag bits (`INP02`). A shared walk of recordings would serve it, the launcher and W26.
- W04: the revised `spec/input.md` §2 adds that a route records the digest and not the contents, which is correct. Its next sentence lists what to supply for a replay (plan, epoch, switches) and leaves out the data. Name the data there too.
- No regression was found in the revised wording of the passages that decide these findings (input §§2-5, 7 and 9, lang "Data", release "Replay"). The other sections were not compared.
