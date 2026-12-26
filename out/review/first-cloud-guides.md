### I1 · A job limit is not an end-to-end deadline
- Verdict: upheld
- Confidence: high
- Severity: High -> Medium
- Sources: `spec/identity.md:70`, `src/std/net/jobs.puck:271-280`, `src/std/net/httprequests.puck:55-70,78-101,196-205`, `src/std/net/http.puck:33-34,140-171,249-262`, `src/net/native/sockets.puck:89-133`, `src/net/web/net.js:20,44-63`, `tests/nettrials/azure_trials.puck:985-1001`
- Reasoning: The text and the comment at `jobs.puck:271` both promise that all work ends by the limit. `send_once` clamps only `idle_timeout`, once. `connect_timeout` stays at 30 s, and every `send` and `more` starts a new idle window, so a slow drip can pass the limit until the body cap.
  The page has the same fault: `watch` restarts its timer at each chunk. The trial covers only a service that accepts and stays silent, so it passes. The audit misses that `getaddrinfo` takes no deadline at all.
  Against High: the waits between tries and tool runs do respect the limit, the connect overrun is 30 s plus name lookup, nothing is lost or leaked, and outside the trials only one example calls `limit`.
- Recommendation: The audit's direction is right. Simplest form: one absolute `until` in `Http.Request`, taken as the minimum inside `in_time` and for connecting, plus one total timer in `net.js`. State name lookup as the exception.

### I2 · Cache identity differs from grant scope
- Verdict: partially upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/identity.md:39-43`, `src/std/net/credentials.puck:61-62,84-101,125-181,415-430`, `src/azure/entra.puck:616-630`, `src/azure/azure_blobs.puck:489-514`
- Reasoning: Stands: the text says the key covers the want, origin and claims included, and `name_of` hashes neither.
  Falls: that this is a defect in the code. `Credential.key` is documented as "All that decides which grant it gets, so that two of the same share one". No provider under `src/azure` or `src/aws` reads `want.origin` when it gets a grant. Where origin does decide the result, the caller passes it as the extra part (`azure_blobs.puck:493`). `is_for` checks the destination before each send.
  Leaving claims out is useful: a challenge sets `is_new`, and the token with claims replaces the refused one for every job.
- Recommendation: Reject partitioning by default. By claims, later requests would find the revoked token again and be refused again. By origin, each storage account would cost another token. Correct the sentence: the key is credential, scope, region and tenant, and the origin is checked per request.

### I3 · The validity margin depends on the acquisition path
- Verdict: partially upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/identity.md:43-48`, `src/std/net/credentials.puck:73-74,137-144,156-175,188-209,230-242,647-665`
- Reasoning: Stands: "Nobody takes a grant with less than 30 seconds left" is false for a fresh grant, a fixed token and `recall`. Kept grants also need strictly more than 30 s, so exactly 30 is refused where the text allows it.
  Falls: that every path should share the minimum. The margin exists so that a kept grant is replaced in time. For a fresh grant or a token the program supplied there is nothing better to fetch, so a cutoff turns a usable credential into a certain failure. A service that refuses it is already handled by `hears`.
- Recommendation: Do not add the common minimum. Say "a kept grant with 30 seconds or less left is not reused", and add one case at the boundary.

### I4 · Chains can remember one member
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/identity.md:50-52`, `src/std/net/credentials.puck:549-614`, `src/azure/azure_chains.puck:291-311`, `src/aws/aws_credentials.puck:1417-1429`, `tests/nettrials/azure_trials.puck:725-731`
- Reasoning: The facts are right, but the behaviour is chosen and documented at the declaration: "With [sticks] that one alone is asked from then on, as fits a machine on which only one can ever work." Trials read the choice with `chosen_name`. Only the spec omits it.
  The choice never resets, so a chosen member that later fails has no fallback. The cap of 64 cannot matter for the chains in the tree, which have at most 11 and 5 members.
- Recommendation: One sentence in the spec: with `sticks`, which both usual chains set, the first member that works is the only one asked for as long as the credential lives. No fresh search is needed.

### I5 · Request options differ by platform
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/identity.md:68-71`, `src/std/net/httprequests.puck:62-68,108-130`, `src/std/net/http.puck:35-36,228,247-258,279-288`, `src/std/net/trusted.puck:7-22`, `src/net/web/net.js:36-43`, `src/azure/managed_identities.puck:154-180,240-252`
- Reasoning: A page sends no agent and reads no proxy variable, a pinned request skips the proxy, and hosts in `Trusted` are never tunnelled. The text states none of this and says "each host that `NO_PROXY` does not name".
  Each exception is sensible: a browser owns its own route, and pins and near hosts are for the platform's local identity endpoints. No request loses TLS or reaches a wrong host. I found no trial that sets a proxy.
- Recommendation: Document the native scope and the exceptions (page, pinned, near hosts) and that lower-case names win. A single transport policy is not achievable in a page, so drop that option.

### I6 · Multipart size is configurable
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: `spec/identity.md:91`, `src/std/net/storage.puck:14-16,60-61,248-287,379-394,451-453,479-489,520-530`
- Reasoning: Checked: 0 means 8 MiB, parts are clamped to 5 MiB..1 GiB and grow in whole MiB to stay within 10,000, and lanes default to 4 with at most 16. With 16 MiB asked for, 9 MiB does take the single path.
  The declarations of `How.part_bytes` and `How.lanes` already say most of this. The spec's "(8 MiB)" reads as fixed. The 5 MiB floor also moves the threshold: asking for 1 MiB still sends up to 5 MiB in one request.
- Recommendation: The audit's is right, and one sentence is enough: 8 MiB by default, `How.part_bytes` and `How.lanes` change it, never below 5 MiB.

### I7 · Challenge and transport retries use separate counters
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/identity.md:49,66`, `src/std/net/credentials.puck:16-17,462-497`, `src/std/net/httprequests.puck:32,196-205`
- Reasoning: The example holds: 401 (heard 1), 503 (turn 0), 503 (turn 1), then a third send after the refusal. The module comment gives the intent: a service that wants another grant "gets one, twice at most". So the two limits another grant, not every later send.
  The total is bounded: `tries` + 2, or 6 sends of the request by default. Requests that fetch the grant have their own tries on top, which the audit does not mention.
- Recommendation: Reword only: "at most two new grants after refusals; these do not count as attempts, so a request is sent at most `tries` + 2 times". No hard cap is needed.

### D1 · A 600-tick wait report may be obsolete
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: `spec/author.md:146-148`, `src/puckc/running.puck:1270-1330`, `src/node/scheduler.puck:3198-3211`, `src/puckc/why.puck:276-316`, `src/puckc/ticked.puck:23`
- Reasoning: I searched `src/node`, `src/puckc`, `src/stub` and `src/os` for 600 and for messages that name a wait or a script. None reports a waiting script by age. The end of a run says tick, state and hash for each world (`say_all`) and tick times (`tell_times`), nothing else.
  The first commit of this history (caa826be) already has the sentence, and the same searches of its `src/node` and `src/puckc` find no producer. This can be called confirmed instead of suspected.
- Recommendation: Delete the sentence and point to `puckc why` on the script, which already prints where it waits and since when. No new report is needed.

### D2 · Diagnostic punctuation is not generally tested by Cases
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: `spec/words.md:12-13`, `src/puckc/cases.puck:224-286`, `src/compiler/said.puck:699-718`
- Reasoning: `differences` compares file, line, code, trust and quoted fragments. Nothing looks at a line break or the last character of `problem`. `is_sentence` checks the text of rules, where a final period is required, so it is the opposite check. A search of `src/puckc` and `src/compiler` for period checks found no other one.
- Recommendation: Every message of a case passes through `Cases.differences`, so test the problem there in a few lines and the spec becomes true as written. Unknown: how many messages break the rule today. If the check is unwanted, delete the sentence.

### D3 · The first sentence can cross a source line
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: `spec/words.md:48-49`, `src/compiler/documents.puck:1-2,76-95,107-114`, `src/puckc/asking.puck:381,487`, `src/puckc/referring.puck:536-540,759,798`
- Reasoning: `join` puts a space between ordinary lines, and `first` stops at a newline or at a period followed by a space. The audit's example therefore gives "Returns the time in ticks." The module comment names this as the purpose: "the lines of a paragraph in one". The code is right and the text is wrong.
- Recommendation: Change "the first sentence of the first line" to "the first sentence". Cutting at a source line would only truncate summaries.

### D4 · The recorded checksum does not identify the vector file
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/vectors/xxh3-128/provenance.txt:10`, `spec/vectors/xxh3-128/values.txt:1-4`, `src/std/hashing/xxh128.puck:458-488`
- Reasoning: The mismatch is real (`dc06a429...` against `e31f2583...`), and its cause can now be shown. Replacing `src/std/hashing/xxh128.puck` with `src/std/hashing/xxh3.puck` in the comment on line 4 gives exactly the recorded `e31f25834de3744e9071985ee6d0f21ee6e8249b5a10d0fd0d724b964a928f34`. So the module was renamed and the comment followed. No value, space or line ending changed.
  I also recomputed the 377 lengths and the SHA-384 over the values. Both match the example. The upstream file was not fetched.
- Recommendation: The transformation needs no new investigation. Update the one hash, or better, remove the module path from `values.txt` so that a rename cannot break it again.

### D5 · The state table describes a run limit as a per-world tick count
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: `spec/states.txt:1,14`, `src/puckc/outcomes.puck:18-20,124-131`, `src/node/scheduler.puck:3164-3181`, `spec/input.md:180`, `worlds/harbor/boats.puck:61`, `worlds/harbor/tide.puck:41`
- Reasoning: The header says each world is after 36000 ticks, and the tide row says 18000. The rates confirm that both span 600 s. The stop rule itself is documented in `input.md`, each row carries its own tick, and `puckc states` replays the folder the same way, so no comparison goes wrong.
- Recommendation: Change the constant `head` and line 1 together to "at the end of a run of 36000 ticks (ten minutes at 60 Hz)". That wording holds whatever is decided for W17, so it need not wait.

### D6 · Stored timing keys and measurement methods are incompatible
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/times.txt:1-115`, `src/puckc/timing.puck:22-25,100-114,121-190,202-236,247-309`, `src/puckc/usage.puck:316-325`, `.claude/skills/puck-vnext/SKILL.md`
- Reasoning: I recounted the keys: 16 jobs and 112 old keys, 20 jobs and 100 new ones, 32 shared, 80 gone, 68 new. The exit code is 1 without any slowdown.
  The tool handles this openly: it counts new and gone lines and says that `puckc times --keep` writes those of today, and its help says that a missing line exits 1. So this is a stale record, not a fault in the tool. The skill allows timings only when the owner asks.
  The quiet risk is the 32 shared keys (`check` and `total`), which are compared although the method and machine differ.
- Recommendation: One owner-approved `puckc times --keep`. It rewrites the header and all rows, so neither a schema version nor a legacy reader is needed.

### D7 · Ownership of the measured-error checks is unclear
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: `spec/best.txt:9,14-22`, `spec/loops.txt:6-8`, `spec/best.puck:1-4`, `src/puckc/prices.puck:26,170`, `src/compiler/pipelines.puck:1190`
- Reasoning: `prices/measured` and `x86/model` appear only in these records and in `best.puck`. No command, source, tool or design file has them, and neither does the first commit of this history. Both records say that what timed them is not in the repository, but they describe the error checks in the present tense as if those ran. In the code, `best.txt` is named only in a comment.
- Recommendation: Call it confirmed for this repository. Put the sentences in the past tense and keep the error figures as history. A new comparison is separate work and is not needed to correct the text.

## Totals
- upheld: 12 (I1, I4, I5, I6, I7, D1, D2, D3, D4, D5, D6, D7)
- partially upheld: 2 (I2, I3)
- overturned: 0
- duplicate: 0
- unresolved: 0

Severity lowered: I1 High -> Medium; I2, I3, I4, I5, I7, D4 and D6 Medium -> Low. None raised.

## Notes for the consolidator
- All by reading, searching and hashing files. No Puck probe, suite, build or network request was run.
- New defect, beside I1: `examples/guide/server/downstream.puck:45-53` sets `j.limit(60)` and `until` before `accept`, which waits up to an hour. A caller who arrives after 60 s of quiet gets an expired limit: its request is dropped, or its calls fail with "there is no time left". Both lines belong behind `accept`. By reading only, not run.
- New, minor, beside I7: `Credentials.send` never clears `is_new` in its own want after a handled challenge (`credentials.puck:471-495`), so each later transport retry fetches another new grant instead of taking the kept one (`credentials.puck:140`).
- New, minor, beside I6: `upload_file` takes the single path up to `part_bytes`, a `u32`, but reads at most 2 GiB (`storage.puck:485-487`). With `part_bytes` above 2 GiB, a file between the two fails as "cannot be read".
- Most of this group is text that lags the code: I2 to I7, D1, D3 and D7 need only wording. Only I1 needs a change in library code. D2 needs a small check or a deletion. D4, D5 and D6 change reference data (D5 also its producer).
- D5 does not depend on W17 if the header speaks of the run.
- Revised text: I saw no regression in `identity.md`, `words.md`, the quoted part of `author.md` or `vectors/README.md`. The disputed sentences were carried over unchanged. One omission in both versions: a request that times out from silence is retried too (`httprequests.puck:164`, `jobs.puck:438`), which the "Retry conditions" row does not list.
