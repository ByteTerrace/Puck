# Second reading of ten High findings (group second-highs-A)

Read by source inspection at 3df08eb335 (its `spec/` by `git show`, the code in this worktree). No probe was compiled, no suite was run, no failure was induced.

### W25 · Late fallback can bypass coordinated rollback
- Verdict: upheld
- Confidence: high
- Severity: High -> Medium
- Sources: original `spec/input.md` §4 (Resume); `src/node/scheduler.puck:2687-2732, 3462-3530, 4310-4375, 4553-4576`; `src/node/refusals.puck:38`
- Reasoning: §4 says to roll back every world past the instant of the one that fell back. `agree` passes over a world with `until != 0` in an uncounted run and sets `agreed` for good. `first_plan` can later set `older = 1` for that world, and `starts_together` then activates it beside peers that have ticked. No later check rolls them back. That the others start first is deliberate (comments at 2687-2689 and 4317), but the spec does not say so.
  The trigger is wider than the audit's: if `newer` is damaged at once (`fell = true`) and `older` is busy, `until` is set too, and the loop over `fell` skips the world because it is not `prepared`.
  Against High: it needs damage AND a passing failure at one start, and two worlds that dealt with each other in the last minute. `start_boot` logs "the saves of the worlds are not of one instant", which is near §4's "log the mismatch and continue". The result (things doubled or lost between worlds) is then saved, so it is not Low.
- Recommendation: the audit's (wait for every restore) is right but costs every start with one busy file up to 15 s. At least wait for a world with `fell` set, which costs nothing otherwise. For busy-then-damaged, wait, or let the world not start in this run once a peer has ticked.
- Would reverse the audit's verdict: no, very sure

### W04 / L1 · World data across runs and missing replay dependencies
- Verdict: upheld (W04 as a defect of the code more than missing text; L1 as a small conflict of wording)
- Confidence: high
- Severity: High -> Medium (L1 alone: Low)
- Sources: original `spec/lang.md:1064-1069`, `spec/input.md` §2, `spec/release.md:119`; `src/puckc/running.puck:1141-1185`; `src/stub/stub.puck:459-479`; `src/stub/replays.puck:54-135`; `src/node/scheduler.puck:1524-1582, 1934-1941, 2081-2082`
- Reasoning: W04: "a replay needs the same bytes" puts the duty on the person, but nothing checks it. `show_data` gives an empty view for a recorded digest that is not open. This is reachable in ordinary use: record with `--data map=a`, run again with another file, replay. `give_data` replaces the line of `map`, so the old digest is not opened although its object still lies in `objects/`. The chain hashes the digest and comes out equal, and only the state hash in the log differs.
  Against High: no save is touched, and the printed state hash shows it to somebody who compares.
  Live resume is NOT affected: `put_data` seals a zero or a new route from the current list, so what the tick reads is what is recorded.
  L1: within one run the list is read-only and opened once (`open_all_data`), so "the same on every tick" is true per run, and input §2 already allows a change. Only a world that caches facts of the data across a resume is misled.
- Recommendation: for worlds that play a recording, open each nonzero digest by content from `objects/` (also digests that a `--from` checkpoint holds in state, for which no later route comes) and refuse if one is missing. Do not refuse live resume as the audit proposes: zero is recorded there and is deterministic. L1: one sentence in lang.md, "the same on every tick of a run; a later run can be given other bytes, which a route records".
- Would reverse the audit's verdict: no, very sure (I would reverse its advice on live resume)

### W26 · Replay skips tick-number checks across a switch
- Verdict: upheld
- Confidence: high
- Severity: High -> Low
- Sources: original `spec/input.md` §§2-3; `src/stub/replays.puck:117-135`; `src/node/inputs.puck:290-317`; `src/node/scheduler.puck:1933-1970, 1977-1999, 3558-3568`
- Reasoning: `Inputs.recorded` has one caller and ends at the first scheduled switch after the start, and it skips the records that a checkpoint covers. `seal` writes the expected tick itself, so `Inputs.check` cannot see the number in the file. `walk` calls bits 2-7 a switch (`INP21` for `INP02`). All as the audit says.
  Reachability: the only writer in the tree, `keep_lists`, numbers without gaps and replaces the record of a retried tick, and a recording is named by its hash, so rot is refused earlier. Only a hand-made file has such numbers.
  Consequence: none for state or memory. The lists are still checked against the plan of their tick, and the sealed input and the chain are those of the same file with right numbers. What is lost is the refusal.
- Recommendation: the audit's place is right and cheap: in `walk`, compare `r.long()` with a counter and tell bit 0 from the reserved bits. No second walk is needed.
- Would reverse the audit's verdict: no, very sure (only its severity)

### W05 · Duplicate questions can pass replay validation
- Verdict: upheld
- Confidence: high
- Severity: High -> Low
- Sources: original `spec/input.md` §2 ("one for each function and asker"; "Reject … duplicates"); `src/node/inputs.puck:92-118`; `src/node/plans.puck:766-774, 1037-1060`; `src/node/scheduler.puck:1788-1801, 1839-1854`
- Reasoning: the loop over questions checks index, asker and payload and keeps no key, unlike the lists beside it. Two numbers 8 and 9 for one row of a function that answers at once both pass `is_new`, so it runs twice. For a script, `running` stops the second. An equal number is ignored.
  Disproof sought: live play cannot make it. `waiting` reads one pick for each (function, row), and `shuffle` only reorders them. So only a hand-made recording has it, played by the person who made it.
  The second call stays in bounds (row, question size and `room` are checked) and is deterministic. The effect is a noncanonical replay accepted, not a hole in authority.
- Recommendation: keep the rule. The spec keeps each function's questions together, so a bit for each row, cleared when the function changes, is enough. If grouping is to be relied on, check that too.
- Would reverse the audit's verdict: no, very sure (only its severity)

### W08 · Restore accepts nonzero padding in a pool header
- Verdict: upheld
- Confidence: high (from reading; not run)
- Severity: High -> Low
- Sources: original `spec/layout.md` §§7-8; `src/std/contracts/measures.puck:118-143`; `src/std/contracts/layouts.puck:130-134, 625-641, 677-715, 740-751`; `src/node/scheduler.puck:3678-3702, 3718-3733`
- Reasoning: recomputed for one slot: bits 0-7, generation 8-11, number at align(12, 8) = 16. `covered` jumps over all of `heads` (24 bytes), and `peopled` and `is_made` read only bits, generations and numbers. Bytes 12-15 are seen by nothing. The gap exists only for an ODD number of slots; the audit does not say so.
  Reachability: pages start as zeros and pool operations write only the named fields. A checkpoint must match two SHA-256 names and the state hash, so damage is caught before. Only a checkpoint made on purpose passes, and whoever can make one can equally choose any valid state.
  Consequence: another state hash for the same logical state. No memory or rule is at risk.
- Recommendation: the audit's: in `mistake`, for a pool, test the four bytes between the generations and `numbered` for zero. Do not loosen the spec.
- Would reverse the audit's verdict: no, sure (only its severity)

### W15 · Replay can send datagrams
- Verdict: upheld
- Confidence: high
- Severity: High -> Low
- Sources: original `spec/input.md:503-513`; `src/stub/stub.puck:111-149, 384-420`; `src/node/scheduler.puck:1299-1308, 1943-1949, 2147-2185, 2826-2857`; `src/os/linux/datagramsockets.puck:22-63`; `src/puckc/running.puck:734, 1024`
- Reasoning: §9 says a replay sends none. `stage_of` checks `counted()`, `networked()` and the size of the export, not the tape, and `send` opens the port. True as claimed.
  Narrow: it needs `--play` and `--network` typed together at the launcher itself (`puckc` has no `--play`), no `--ticks`, and the replay in front. `settle_patterns` puts a replay in front only if NO standalone world with devices runs, so in a mixed launch the live world has the socket and the replay sends nothing. What remains is mostly a game of one world, where `--network` has no use.
  Consequence: a port is bound and recorded messages go again to recorded addresses. §9 already tells receivers that datagrams come twice and are untrusted.
- Recommendation: one condition in `stage_of`, `length(tape(&w)) == 0`, stops sending and binding together. Better than refusing the pair of flags.
- Would reverse the audit's verdict: no, very sure (only its severity)

### W16 · Who validates authority transfer?
- Verdict: partially upheld
- Confidence: high
- Severity: High -> Low
- Sources: original `spec/input.md` §4 ("The channel tool signs leases. Local resume uses only the checkpoint."); `src/channel/channel.puck:218-242`; `src/channel/papers.puck:150-172`; search for `lease` in `src/` and `spec/`
- Reasoning: stands: no code reads a signed lease, and the text does not name who checks the chain of leases or what refuses a conflicting one. `is_lease` checks tag and length alone, so an epoch-0 body from tick 2 is signed.
  Falls: that this is a High matter now. §4 already divides the work: the tool signs, local resume takes only the checkpoint. No path in the tree accepts, sends or acts on a lease, so no wrong holder can advance a world by it. It is a format fixed ahead of its reader. A signing tool does not have the predecessor that a check would need.
- Recommendation: one sentence in §4: nothing in this tree verifies leases yet; whoever accepts one must check signer, epoch, tick, checkpoint and predecessor against the last lease it accepted. Design the verifier with the transfer itself. Optionally have the signer refuse an epoch 0 that is not (tick 1, two zero digests), which it can judge alone.
- Would reverse the audit's verdict: no for the open question, sure; yes for its place among the High ones

### R1 · Reclamation can precede index durability
- Verdict: upheld (as a mismatch of the letter)
- Confidence: high
- Severity: High -> Low
- Sources: original `spec/release.md` §4 (steps 1-5, "Delete only this process's saves after …"); `src/stub/saves.puck:247-284, 312-352, 392-395, 471-495`; `src/stub/installs.puck:368-389, 429-508`; `src/stub/cas.puck:571-631`; `flushes_moves` in `src/stub/{linux,win,web}/os.puck`
- Reasoning: saving C on Linux: the round (C, B) is synced and moved, the index entries are written `.later`, then `finish` deletes A while the index on the disk can still name (B, A). The text asks for the synced index. On Windows and the web the entries are flushed at once, so only a failed entry write gives this there.
  Against the consequence: the round is on the disk before any deletion, and every reader (launch, `recall`, the next save) finishes it first. A crash alone loses nothing. If the round is ALSO damaged, the old index gives B, which is whole. A is missed only if B is damaged as well: a crash and two damaged files.
  The design already rests on the round: `put_world` overwrites both copies of an entry unsynced, so a crash can tear both, and only the round mends that. Keeping A longer would not change it.
- Recommendation: change the text, not the code: "after two newer checkpoints continue them and neither the synced index nor a durable round that replaces it names them". Deferring the deletion costs a copy of each arena and guards almost nothing.
- Would reverse the audit's verdict: no on the mismatch, very sure; yes on its recommendation

### R2 · An uncertain save can be acknowledged
- Verdict: partially upheld
- Confidence: medium-high
- Severity: High -> Medium
- Sources: original `spec/release.md` §4 (step 3, Quit); `src/stub/saves.puck:215-289, 392-395`; `src/stub/installs.puck:366-389, 429-508`; `src/node/scheduler.puck:4080-4106, 4187-4225, 4246-4280`
- Reasoning: stands: after `.unsure` in the LAST save the worlds are answered `.kept`, `finish_round(keeps = false)` tries the sync again and its result is thrown away (line 240). The node then logs a plain "checkpoint … after tick" and no `REL23`, which the spec wants for a failure of the index. The player is told nothing.
  Falls: for periodic saves nothing is lost silently. Both saves stay, as step 3 asks, and the next `save_all` begins with `finish_round`, which syncs the round again and refuses with `REL23` if it cannot. That also runs at exit with an empty list, if no world has ticked since. The "bounded final retry" that the audit asks for exists already; only its result is not used.
  Loss needs a failed sync after a visible rename AND a crash of the system before the next start. It then costs what was played since the save before: about a minute, or the session for a world that is saved only at exit.
- Recommendation: smaller than a pending state: keep that `place` said `.unsure`, and if the `finish_round` at line 240 then fails too, refuse with `REL23` (and answer not `.kept`). Do not say it for every failure of that call: after a certain round, a failed sync of the index loses nothing.
- Would reverse the audit's verdict: no for the last save, sure; yes for periodic saves, fairly sure

### P22 · Browser persistence does not enforce all published guarantees
- Verdict: partially upheld
- Confidence: medium-high (no browser was run)
- Severity: High -> Low
- Sources: original `spec/web.md` §§11-12; `src/stub/web/page.js:30-77, 401-420, 568-583`; `src/stub/web/system.js:57-77`; `src/puckc/pageserving.puck:1-42`; `src/puckc/followed.puck:88-136`
- Reasoning: stands: `kept.mine = !locks || …` takes a missing lock interface for ownership, against "a lock lets one page keep files". Reach: the memory64 and JSPI browsers that §12 requires all have Web Locks, so it is missing only on an insecure origin (plain http from another host). `puckc page --serve` listens on 127.0.0.1 alone, which counts as secure.
  Falls: relaxed durability does not break the promise. Each transaction holds the files as at one moment, overlapping ones commit in their order, so a power cut costs the newest turns and leaves an earlier whole moment, which the round protocol mends as on a disk. §11 does not promise that a write is durable when the program is told so.
  Falls: the two transactions of the author callback split the compiler's cache from the store, and each is whole. That callback gets only what `puckc` wrote; `log.txt` is written by the launcher, whose listener filters it. `puckc` only removes or reads it.
  Not in the audit: a transaction that aborts (quota) is reported but its paths are not written again, so a later one can commit an index that names a file which was never kept. The launcher then falls back to `older`.
- Recommendation: `kept.mine = !!locks && await …`: one line, and the page already says that it keeps nothing. Use `is_passing` in both filters for tidiness. An acknowledgement for each save is not needed. After an abort, keep its paths and put them into the next transaction.
- Would reverse the audit's verdict: yes for durability, transactions and `log.txt`, fairly sure; no for the missing lock

## Totals

Ten findings (W04 / L1 counted once): upheld 7 (W25, W04 / L1, W26, W05, W08, W15, R1), partially upheld 3 (W16, R2, P22), overturned 0, duplicate 0, unresolved 0.

Severity: none stays High. Medium: W25, W04 / L1, R2. Low: W26, W05, W08, W15, W16, R1, P22.

## Notes for the consolidator

- The audit's facts about the code held up. Its ratings did not: W26, W05 and W08 need a file that no program in the tree writes, made by hand with its hashes, and each then has a bounded, deterministic effect. If a recording or checkpoint from strangers becomes a supported thing, rate the three again together.
- W25 and W04 are the two to mend first. W25 has a second trigger that the audit missed (damaged `newer`, busy `older`), which can be closed without delaying any healthy start.
- W04: mend it for replays only. Live resume with missing data records a zero route and is deterministic.
- R1 and R2 are one protocol. The durable round, not the index, is what counts, and the text in release.md §4 could say so once. Then R1 is a matter of wording and R2 is one lost result at exit.
- W15: the audit asks for tests of mixed live and replay launches, but with a live standalone world the replay is not in front and sends nothing. The case to test is a replay alone with `--network`.
- Revised text, in the sections read for these findings (input.md §§2-4 and 9, release.md §4, web.md §11, lang.md Data): no requirement lost. input.md §2 now lists "the same genesis plan, epoch and switches" for reproducing the chain. That is right for the chain, but the state also needs the same data bytes, which only the sentence before hints at.
- Not checked: behavior of real file systems after a failed sync, IndexedDB under quota or power loss, and W08 by a compiled probe. The browser facts in P22 (Web Locks, order of transactions) are from general knowledge, not from a source in the tree.
