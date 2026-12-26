# Challenge: first-saves (R1, R2, P22, P26, R3, R4, C1–C4)

Judged by reading the source at 1d498b4ccc. No probe, build or suite was run.

### R1 · Reclamation can precede index durability
- Verdict: upheld
- Confidence: high
- Severity: High -> Low
- Sources: `spec/release.md:339-343` (original `:256-259`), `src/stub/saves.puck:243-288,390-394,475-495`, `src/stub/installs.puck:368-390,418-500`, `src/stub/cas.puck:571-605`, `src/stub/win/os.puck:358`
- Reasoning: The text wants the synced index to stop naming a save before it goes. `place_round` leaves the entry writes of C to a later `settle` (Linux only, Windows flushes at once), and `finish` then deletes A. So the letter is broken.
  It is deliberate: `saves.puck:390-391` keeps the old files only "unless that is on the disk for sure", where "that" is the round, which is synced at `installs.puck:380` before any deletion.
  An invariant holds: the index of B is settled (`saves.puck:268`) before round C replaces round B, and round C is durable before A goes. A crash replays C.
  Losing A matters only if the round is damaged after its sync, and even then the old index names B first, which is still there. B has to be bad too.
  In that same case both unsynced index copies (`installs.puck:496-497`) can be torn, which refuses the launch (`REL17`) whether or not A exists.
- Recommendation: Not the audit's deferral: it keeps one more snapshot per world and does not cure the torn copies. State the rule that the code follows: delete once the round that no longer names a save is synced.

### R2 · An uncertain save can be acknowledged
- Verdict: partially upheld
- Confidence: high
- Severity: High -> Medium
- Sources: `spec/release.md:317-319,346-349` (original `:236-238,261-264`), `src/stub/installs.puck:376-380,429-488`, `src/stub/saves.puck:236-240,276-284,392-395`, `src/node/scheduler.puck:4091-4110,4195-4218`
- Reasoning: Falls: "both candidates" are preserved already. On `.unsure` the index is untouched and nothing is deleted, as the text demands. During play the next save first runs `finish_round`, which syncs the round and its rename again and says `REL23` if that fails. A bounded final retry exists too (`saves.puck:240`).
  Stands: at exit the answer of that retry is dropped. An unsure move followed by a failed retry logs "checkpoint …" with no `REL23`, against "`REL23` for index failure". An unsure periodic save also resets `told` and says nothing until the next save.
  Harm needs two failed syncs and then a crash before writeback. The game then returns to the save before, silently.
- Recommendation: No pending state is needed. Remember that the last round was `.unsure`, and if `finish_round` then does not return `.whole`, say `REL23`. Do not warn when the round itself was synced and only the index is behind, since the next launch finishes that.

### P22 · Browser persistence does not enforce all published guarantees
- Verdict: partially upheld
- Confidence: medium
- Severity: High -> Low
- Sources: `spec/web.md:366-377` (original `:225-231`), `src/stub/web/page.js:30-80,410-421,570-585`, `src/stub/web/system.js:56-70,599-617`, `src/stub/web/os.puck:147-211`, `src/puckc/pageserving.puck:17-42`
- Reasoning: Stands: `!locks ||` fails open, so two pages without Web Locks both write. The author callback uses two transactions and does not exclude `log.txt`.
  Reach of the first: to my knowledge (not checkable in the repository) every browser in the §12 table has Web Locks, but only in secure contexts. `puckc page --serve` is on 127.0.0.1, which is one. What remains is a page put on a plain HTTP host.
  The split separates compiler cache (`/out/c`) from the store. The store's own files still go in one transaction, so saves stay consistent. A kept `log.txt` is harmless.
  Falls: durability and acknowledgement. §11 promises files "as they were at one moment", which is atomicity, and one IndexedDB transaction gives that. No text promises that a save has reached the disk, and an aborted transaction is reported (`page.js:70`).
- Recommendation: Smaller than the audit's: make a missing `navigator.locks` mean "keeps nothing" (the message exists) and use `is_passing` at line 579. State that the browser may lose the last moments. No lease and no completion signal.

### P26 · Partial and empty player data
- Verdict: overturned
- Confidence: medium
- Severity: Low -> None
- Sources: `spec/web.md:328-335` (original §9), `spec/lang.md:1459-1461` (original `:1066-1067`), `src/stub/web/page.js:453-468,597-606`, `src/stub/stub.puck:457-479`, `src/node/scheduler.puck:1530-1584`
- Reasoning: Empty versus absent is defined: the data is "read-only and the same on every tick, and empty if nothing is given" (original `spec/lang.md:1067`). A world cannot tell them apart by design, so storing no object for a zero-byte file loses nothing that it could see.
  The prompt follows its text too: "If a world asks for data and has none, the page asks the player for a file or words for each name". `open.every(...)` is "has none". `page.js:600` says that asking once is intended, since a player may leave a name empty on purpose.
  Residue, a wish and not a discrepancy: with `?play=` the Data button is hidden, so a name that a later version adds cannot be given there.
- Recommendation: Drop it. A prompt for each missing name would ask again at every start for what was left empty on purpose.

### R3 · The selector has its own program limit
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `src/selector/selector.puck:27-60,179-180,204-212,306-318`, `src/stub/heads.puck:119-132`, `src/stub/updates.puck:125-139`, `src/channel/publishing.puck:262-270`, `src/stub/channeldownloads.puck:315-327`
- Reasoning: The 268,435,456-byte cap is real, no text of the contract has it, and neither release nor staging checks it.
  The consequence is mild. On update `ready_stub` fails and the active stub runs, so no installation breaks. A first install refuses, but with the wrong reason ("the channel gave no stub").
  A stub that large is far from practice: the whole compiler in `bootstrap/seed` has about 9 MB.
- Recommendation: One sentence in release §2, and one length check in `Publishing.may_release`, which already refuses unfit stubs. No memory budget is needed.

### R4 · Scope of the plan closure
- Verdict: partially upheld
- Confidence: high
- Severity: Medium -> Medium
- Sources: original `spec/release.md:34,145-149`, `spec/release.md:46,212-216`, `spec/plan.md:440-450`, `src/node/scheduler.puck:572-577,618-626,644-677`, `src/stub/host.puck:137-155,209-225`, `src/channel/channel.puck:353-403`, `src/compiler/composer.puck:1156-1165`
- Reasoning: Falls: the claimed gap for an installer. `prepare` follows `before`, and `opened` fetches a plan or layout that is missing from the channel. `map_code` does so for images. §4 gives retention to the channel, which "retains every plan it has served", and the server has no code that deletes objects. History outside the manifest is a design, not an ambiguity.
  Stands, and is sharper than the audit has it: nothing checks that the chain was ever served. A plan carries a derived migration from its direct predecessor only. If the author composed B locally and released only A and C, then C names B, which the channel never got.
  A save of A then cannot reach C (the fetch finds nothing). The old save survives, but the world stops for every such player.
- Recommendation: One sentence that the manifest leaves out `before`, whose plans are fetched on demand. In `puck-channel release` walk `before` until the server has the plan, and upload or refuse the rest with their closures. Do not put ancestors into manifests.

### C1 · Maximum object upload differs by one byte
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/channel.md:42-43,96-97` (original `:16-17,53-54`), `src/channel/serving.puck:23,414-420`, `src/stub/channeldownloads.puck:243-252`, `spec/lang.md:1670`
- Reasoning: The server refuses 4,294,967,296 bytes with 413, although the text gives it 4 GiB and calls the stub's limit "one byte below" that. "By default" is wrong as well: it is a constant and `serve` has no option.
  No supplied client can meet it: `puck-channel` holds each product in one view, and a view spans at most 2³² − 1 bytes.
- Recommendation: The audit's is right: change the text to 2³² − 1 for both sides, and drop "by default" and the "one byte below" sentence. No code changes.

### C2 · The stub limits interim responses
- Verdict: partially upheld
- Confidence: high
- Severity: Low -> Low
- Sources: `spec/channel.md:36`, `src/std/net/httpmessages.puck:289-295`, `src/stub/channeldownloads.puck:136-144,167-195,227`, `src/std/net/http.puck:335-344`
- Reasoning: 101 is refused on purpose and tested (`.refused(101)`), and the text does not say so. That part stands.
  The cap is not eight for a response. The counter is local to `buffered_head`, which `receive_head` calls anew whenever bytes arrive. A ninth 103 fails only if all nine are buffered at one look. Spread over reads, more pass until the 16 KiB buffer is full. So the outcome depends on how TCP splits the bytes.
  `Http.read_response_head` of the standard library does count over the whole response. The channel server never sends 1xx, and a failure only means that the installed release runs.
- Recommendation: Specify "up to eight, and never 101" and have the count kept over the whole response, for example in `Connection`. Documenting the cap alone would describe what the stub does not do.

### C3 · Size validation differs by publication type
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/channel.md:69-70,128-143` (original §§3, 5), `src/channel/serving.puck:499-511,555-561,578-601`, `src/stub/release.puck:248-283`
- Reasoning: `take_build` never calls `wrong_size`, and the record cannot be replaced. The text lists product size for heads and says only "invalid records" for builds, so ambiguity is the right class.
  Only a certified publisher can store such a record. I found no code in the repository that reads or uploads `/d/`, and hashes still guard the bytes, so today nobody is misled.
- Recommendation: The audit's is right and costs two lines: call `wrong_size(b.listed)` after `missing`, and name the size in §5.

### C4 · Long range endpoints disable clipping
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: `spec/channel.md:87` (original `:49`), `src/channel/serving.puck:337-359,380-398`
- Reasoning: 1000000000000000000 has 19 digits, so `range_of` returns `none` and the answer is a 200 with all 100 bytes. A first endpoint of that length also gets 200, where the text wants 416.
  HTTP allows a server to ignore a range, so clients must accept a 200, and the stub sends no `Range`. Only this contract is broken.
- Recommendation: Saturation exists already: `number_of` uses `sat` for each digit. Remove the two `> 18` conditions at line 344 and add an example. Nothing has to be specified.

## Totals

- upheld: 5 (R1, R3, C1, C3, C4)
- partially upheld: 4 (R2, P22, R4, C2)
- overturned: 1 (P26)
- duplicate: 0
- unresolved: 0

## Notes for the consolidator

- No finding of this group stays High. R1 → Low, R2 → Medium, P22 → Low. In R1 and R2 the round (`<store>/round`) is the commit record, and the audit weighs the index as if it were.
- R1 needs only a sentence in the text. R2 needs a report at exit. They need no shared decision on pending states or deferred deletion.
- R4 belongs with `spec/plan.md` §6. Its remaining part is a missing check in `puck-channel release`, not a definition.
- P26 rests on `spec/lang.md`, Data. The zero route in W04 / L1 is consistent with it. Natively a zero-byte file does get a digest (`src/puckc/running.puck`, `give_data`) and in the page it gets none. Worlds see the same empty view, but the recorded routes differ.
- Revised text, `spec/release.md:46-47`: the new definition of closure ("every object they depend on, including dependencies reached through other objects") can be read to include `before`. That makes the point of R4 less clear than the original did. Add the exception there.
- Revised text, `spec/channel.md:36,42,96-97`: the inaccurate sentences of C1 and C2 were kept unchanged.
- The corrected link in `spec/release.md` §5 step 4 (`channel.puck` in place of `publishing.puck`) is right: `collect` is there.
- I noticed no lost requirement in the revised passages that I compared: release §4 (saves, record, retention), channel §§1–5 and web §§9 and 11.
