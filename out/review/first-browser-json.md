### P15 · The web version does not cover the whole deployment
- Verdict: partially upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/web.md:30,374` (original `:23,229-230`), `src/puckc/webpages.puck:95-99,105,134-136,162-170`, `src/stub/web/page.js:539-549,609-611`, `src/puckc/pageserving.puck:87-94`
- Reasoning: The spec says "the digest of all of it"; line 134 hashes only compiler, launcher, `worlds` and `sources`. So the sentence is false for `index.html`, the three scripts, `plays` and `play/*`.
  The claimed consequence falls for the supplied page: its only reader is `page.js`, which clears `/out/c` and decides on an author build of a save. A change of `card.js` should trigger neither, and the served files are revalidated by an ETag of their own bytes.
  `play/*` is made from the hashed inputs, with one gap: only `.puck` files enter `worlds` (105), so a changed `file(...)` asset of a world can change its `play/` bundle and leave `version`. No world of the checkout has such an asset. Its effect on a kept save was not run.
- Recommendation: One sentence: `version` is the digest of `puckc.wasm`, `launcher.wasm`, `worlds` and `sources`, and says when kept compiler output is stale. No manifest digest: it would discard compiler output for each edit of a script, and nothing reads a deployment identity.

### P16 · Wait results differ between the page, helpers and the OS wrapper
- Verdict: partially upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/web.md:205`, `spec/abi.md:390`, `src/stub/web/system.js:295-310,465,581-584`, `src/stub/web/os.puck:40-41,537-540`, `src/stub/host.puck:439-449`, `src/stub/team.puck:399-423`, `src/node/scheduler.puck:3073,4067-4071,4077,4575,4716`
- Reasoning: The status loss stands: the supplied page never returns 1, a helper's `not-equal` becomes 0, and the wrapper turns a host's 1 into `.late`.
  Two parts fall. `Atomics.wait` is the same compare-and-wait operation as `memory.atomic.wait32`, so the helper mechanism is no real discrepancy. On the cooperative path the wrapper has compared the word (538) and no other page thread runs before the import registers the wait.
  No effect was found: every use of `Os.wait_u32` and `host.wait` under `src/` that a search shows drops the result (`let _`, or an unused `let woken`) and callers look at the word again.
- Recommendation: Simpler than carrying three statuses: since nobody reads them, promise only that a wait can end at any time and that the caller must recheck, or drop the result. If it stays, it is two lines (`system.js:583`, `os.puck:539`). Decide together with P32.

### P17 · Browser image capacity across generations
- Verdict: partially upheld
- Confidence: medium
- Severity: Medium -> Low
- Sources: `src/stub/web/launcher/map.puck:39,67-77,123-132,184,236-258`, `src/node/scheduler.puck:127,308,866-890`, `src/node/refusals.puck:64-66`, `src/stub/stub.puck:591-602`, `spec/budget.md:178`
- Reasoning: The 4,096 shared rows, their reuse only after `unmap`, and `.full` when none is free are as described, and `spec/web.md` does not say so.
  The recommended diagnostic exists: no row gives `.full` (101), which the node reports as `.room`, "a node pool is too small for this plan; retire a plan"; a cycle gives `.slot` (21), another number. A refused plan is rolled back by `unmap`.
  Nobody showed a plan or a set of generations near 4,096 images. I did not count the images of a real plan either.
- Recommendation: One line in `spec/web.md` §4: at most 4,096 images are placed at once, over all mapped plans, and more is refused as `BUD04`. No admission accounting. A small mend: for a node plan `stub.puck:591-602` blames the bytes of the code pool, which the web map does not take from.

### P18 · No WebGPU can mean headless success or NOD36
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/web.md:244-245,260` (original `:153,161`), `src/stub/web/page.js:405-407,424-430,554-559,574`, `src/stub/web/card.js:15-18,143`, `src/gpu/web/card.puck:86-103`, `src/node/frames.puck:214-218`, `src/node/refusals.puck:120-122`, `src/stub/web/index.html:22-25`
- Reasoning: The spec says that without WebGPU the node stops with `NOD36`. The supplied page never returns 0: a failed `Card.open` leaves `card` undefined, so `begin` gives 2 and the node plays blind.
  It is deliberate and not silent: the page says "The worlds go on without a picture" as an error, and `?play=` shows its footer when there is one. No program receives a wrong success; the reader is a person.
  The table is also inexact: 2 stands for "no picture is wanted", and the page uses it where one was wanted and none was to be had.
- Recommendation: Document it: 0 makes the node stop with `NOD36`; the supplied page returns 2 instead, says so, and plays on. Whether a player should rather get the better text of `NOD36` is a product decision, not a defect to mend by an opt-in.

### P24 · Web helper cancellation cannot match the native timeout
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/abi.md:528-535`, `spec/web.md:107-109`, `src/stub/web/os.puck:449-450,466-472`, `src/stub/team.puck:45-49,182-187,281-290,303-340`, `spec/lang.md:1073`
- Reasoning: ABI §8 asks for an interruption after 50 µs and names only Windows and Linux. On the web `stop` is empty, and `drain` waits for the range to end. The web text does not say so; the code does: "Nothing stops a call on another thread here: it goes on to its end, and nobody uses what it did."
  The state is the same and world loops are bounded, so this is lateness of one tick and only for an early exit with a very long skipped iteration. That bound can be 2^32 - 1, so the delay has no useful limit. Nobody saw one.
- Recommendation: State the exception in `spec/web.md` §3 and in ABI §8. The audit's preferred change is worse: `split` is not told whether its body can leave early, so declining at run time would take all loops off the helpers; it would need a choice per target in the compiler. Do that only for a measured stall.

### P25 · Web host return type and overwrite boundaries
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: `spec/web.md:223,233` (original `:144,146`), `src/stub/web/launcher/pictures.puck:24-25,50-51`, `src/os/web/datagramsockets.puck:6-23`, `src/stub/web/page.js:343-358`, `src/stub/web/system.js:78-89,543-555`, `src/stub/linux/os.puck:168-169`, `src/stub/win/os.puck:286-288`
- Reasoning: The program imports `send_datagrams` with a `u32` result that the table omits. Its only caller drops it, and a JavaScript host that returns nothing gives 0, so only a host function that is itself WebAssembly would fail to link.
  Mode 3 keeps the tail: position 0 and the larger count, so ABC written over with X is XBC. Both native `open_over` open in place too.
  Also missing: modes 2 and 3 create a file that is not there (`system.js:80-86`).
- Recommendation: Right: add `-> i32` (1 handed on, 0 not) and "in place, does not truncate; 2 and 3 create the file". No change of code. Dropping the unused result is as good.

### J1 · Duplicate handling and cost depend on the destination
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Medium
- Sources: `spec/json.md:155,303-305` (original `:123,237-239`), `src/compiler/checker/derived.puck:677-699,729-730,943-945`, `src/std/text/json.puck:1987-1999`, `src/std/text/jsontrees.puck:109-111,564-572`
- Reasoning: Confirmed by a probe (`probe-json/probe.puck`, run with `out/two check`): with `.repeated_names`, `{"a":1,"a":2}` is refused as `.repeated` for a list of `Json.Entry(u32)`, while a struct takes 2. The option is not tested at line 686.
  That line also scans all earlier entries, n(n-1)/2 comparisons for distinct names, against a sentence that excepts only `write_canonical`. The input is a stranger's text.
  Probed too: `{"q":1,"q":2,"x":3}` with only `.unknown_names` is accepted. And "the last one counts" is a merge for a nested struct: `{"p":{"x":1},"p":{"y":2}}` leaves x = 1 and y = 2, as an absent member keeps its value.
- Recommendation: Have the entry reader test the option and write over the value that it found; that is small. Then correct the cost sentence for entry lists, or use an index where a supply is there, as the tree does. Say that skipped and raw values are only checked for syntax, and decide on the merge.

### J2 · Canonical integer acceptance is not a 17-digit limit
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/json.md:273-275` (original `:213-215`), `src/std/text/json.puck:1302-1306,1349-1382,1490-1493`
- Reasoning: Probed: 100000000000000000 (18 digits) is written as it is, and 9007199254740993 is refused.
  The other half of the sentence is wrong too, which the audit misses: 72057594037927936 (2^56, 17 digits, exact in binary64) is refused, and so is 2^63. The rule is that the shortest decimal of the nearest binary64 equals the integer, not that binary64 holds it.
  The promise that matters holds: no two integers get one form, and what is refused is a fault that the caller sees. So this is wrong wording, not a wrong signature.
- Recommendation: State the rule: an integer is taken if the canonical (JavaScript) spelling of its nearest binary64 is the same number. "Exact numeric round trip" or "representability", as the audit has it, would still be wrong for 2^56. Test 10^17, 2^56, 2^63 and 2^53 + 1.

### J3 · Raw values fail canonical output
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/json.md:220,269-275`, `src/compiler/checker/derived.puck:1043`, `src/std/text/json.puck:65-68,2125-2131`
- Reasoning: Probed: a struct with `id: Json.Value` read from `{"id":1}` is written by `write`, while `write_canonical` returns `false` with `.kind`.
  The code intends it ("Nobody looked at these, and they are not in the canonical form"), but neither the spec nor the comment of `write_canonical`, which names only numbers, says so. It fails closed and at once, so nothing wrong is signed.
- Recommendation: Right: document the refusal, and the way round it (`JsonTrees.write` with a canonical writer), in the spec and in that comment. No automatic parse.

### J4 · Tree writing uses bounded recursion
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: `spec/json.md:303` (original `:237`), `src/std/text/jsontrees.puck:75-119,481-534`, `src/std/text/json.puck:147,154`
- Reasoning: "Nothing calls itself, whatever the text is" is false for `JsonTrees.write`: `put` calls itself at 520 and 529, with `depth left + 1` and `left` at most 1,024. Reading a tree keeps its own list of what is open, so the sentence holds there.
  The effect is small: the bound is declared, so the compiler counts the stack for the greatest depth whatever the text is. It is a fixed cost for each caller, not a danger of a deep document.
- Recommendation: Right to document: reading calls nothing in itself; writing a tree does, at most 1,025 deep, and its whole stack is counted. No explicit stack.

### J5 · Canonical output can take cubic work
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: `spec/json.md:304-305` (original `:238-239`), `src/compiler/checker/derived.puck:1161-1166,1194-1206,1213-1218`, `src/std/text/json.puck:2185-2216`, `src/std/text/jsontrees.puck:509-522`
- Reasoning: Each rank scans the candidates from the start, and each candidate goes over all n. Over all ranks the candidates looked at are 1 + 2 + ... + n in any order, so n^2(n + 1)/2 inner turns, and 505,000 for n = 100 is right. A turn is up to two comparisons, and for integer keys each one writes two numbers as decimals.
  "It compares each with all others" reads as one pass. Maps with an enum as key are not concerned: their names are sorted as the compiler runs.
- Recommendation: Better than a warning is the audit's second idea, and it is simpler than it says: each pass takes the least name above the last one written, and if no such name is left before n were written, two are alike (`.repeated`). That is quadratic, needs no memory, and makes the present sentence true. The tree sorts already where there is a supply.

## Totals
- upheld: 8 (P18, P24, P25, J1, J2, J3, J4, J5)
- partially upheld: 3 (P15, P16, P17)
- overturned: 0
- duplicate: 0
- unresolved: 0

Severity lowered from Medium to Low: P15, P16, P17, P18, P24, J2, J3. Raised: none. Kept: J1 (Medium), P25, J4, J5 (Low).

## Notes for the consolidator
- P16 and P32 are one decision: what `wait` promises (`spec/abi.md:390`). A search found no caller under `src/` that reads the result.
- P24 needs a sentence in `spec/abi.md` §8 as well as in `spec/web.md` §3.
- J2: the audit's recommended wording would bring a new error. 2^56 is representable in binary64 and refused.
- J1: two more behaviours belong into the same decision: repeated unknown names pass without `.repeated_names`, and a repeated nested struct is merged.
- Revised text: the false sentences of P15, P18, J1, J2 and J4 stand in it as they stood in the original (`spec/web.md:30,245`, `spec/json.md:155,273-275,303-305`), so the editorial commit neither made nor mended them.
- Revised text, small: `spec/web.md` now says "opens for append" and "opens for overwrite"; the original "to append" and "to write over" did not say either that both create the file.
- What was run: only `probe-json/probe.puck` and a copy with one false expectation (`probe-json/ctl/`), which failed as it should. The probe ran with the compiler and library of the `next` checkout at 3df08eb335. All findings of the browser were judged by reading; no browser was run.
