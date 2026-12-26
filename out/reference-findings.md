
## Installation, save durability and distribution

### R1 · High · Confirmed discrepancy · Reclamation can precede index durability

**Contract.** `spec/release.md` §4, Installed worlds and replays, permits deletion only after two successors and a synced index no longer referring to the save.

**Trace.** `src/stub/installs.puck:378–389,492–500` returns `.kept` after a durable round even if an entry write fails. Successful index writes request `.later`. Linux defers sync until settlement (`src/stub/cas.puck:573,618–631`). `src/stub/saves.puck:267–283,392–394,475–495` settles before placing this round, then treats `.kept` as sufficient for deletion. There is no intervening index sync. For checkpoints A, B, C, committing C may delete A while the durable index still names B and A. A valid round can repair the index. If that round is subsequently unreadable or damaged, a fallback can be missing. This is an ordering mismatch, not evidence of observed data loss.

**Decision.** Defer reclamation to the next successful index settlement (more temporary space), sync each index before deletion (more I/O), or explicitly allow a durable round to substitute for the synced index (weaker recovery after damage). Recommend deferred reclamation, including a final settlement on exit. Verify with an interrupted save and a failed second index write.

### R2 · High · Confirmed discrepancy · An uncertain save can be acknowledged

**Contract.** `spec/release.md` §4 requires both saves to survive uncertainty, a warning on failure and REL23 for a final index failure. The meaning of success after an uncertain rename needs a decision.

**Trace.** A failed sync after a visible rename returns `.unsure` at `src/stub/installs.puck:376–380`. `src/stub/saves.puck:276–284,392–395` skips deletion but sets each pending result to `.kept`. Line 240 ignores the final recovery result. `src/node/scheduler.puck:4208–4225` advances the checkpoint and saved tick on that answer. If the rename is visible but sync and subsequent recovery both fail, the caller can report a saved tick without establishing durability.

**Decision.** Preserve both candidates and surface a pending result until recovery establishes durability, or retry synchronously before acknowledging (longer shutdown). Recommend an explicit pending state with a bounded final retry and REL23 on unresolved shutdown. This is distinct from R1 even if no file is deleted.

### R3 · Medium · Missing documentation · The selector has its own program limit

**Contract and behavior.** `spec/release.md` §§2, 4–5 discusses pinning and staging. `spec/channel.md` §4 describes general objects. `src/selector/selector.puck:27–54,179,309` caps program reads and downloads at 268,435,456 bytes. `src/stub/heads.puck:119–132` uses the declared object size. A 257 MiB stub fits the channel but cannot be installed by this selector. A release may therefore be distributable without being launchable.

**Decision.** Adopt the selector cap across publishing and staging, or raise it with an explicit memory budget. Recommend agreeing on a program cap and checking it at release creation, before upload.

### R4 · Medium · Ambiguity · Scope of the plan closure

**Contract and behavior.** `spec/release.md` §§1 and 5 call for the transitive closure. §4 separately requires retention of later plans via `before`. `src/channel/channel.puck:354–401,445–463` enumerates current images, layouts, question/answer schemas, frame and shader dependencies. It does not walk the plan's predecessor chain. `src/channel/serving.puck:555–568` and `src/stub/heads.puck:119–132` check listed objects. For a plan C following B following A, a new manifest need not list B. An installer copying that manifest's products alone cannot assume it can migrate an A save.

**Decision.** Define closure for direct launch separately from historical migration availability (compact manifests, retained history required), or require all migration ancestors in each release (larger manifests). Recommend separate definitions and a publication check for required history. Cross-check with `spec/plan.md` §6.

### C1 · Medium · Confirmed discrepancy · Maximum object upload differs by one byte

**Contract and behavior.** `spec/channel.md` §§1 and 4 allow 4 GiB by default, one byte above the stub. Both `src/channel/serving.puck:23,414–420` and `src/stub/channeldownloads.puck:244–252` cap objects at 0xFFFFFFFF. A declared 4,294,967,296-byte upload gets 413 before the body. A client using the published maximum cannot upload it.

**Decision.** Align the text to 2³² − 1, or extend both transfer paths and downstream size checks. Recommend the common existing limit, with boundary cases at and above it.

### C2 · Low · Confirmed discrepancy · The stub limits interim responses

`spec/channel.md` §1 says the stub skips 1xx responses. `src/std/net/httpmessages.puck:289–295,495–496` excludes 101 and bounds interim replies at eight. `src/stub/channeldownloads.puck:158,181–210` uses both decisions. A ninth 103 can prevent the client from reaching the final 200. Recommend specifying the cap and treatment of 101. An alternative would allow additional interim responses up to a time or byte budget, complicating client resource accounting.

### C4 · Low · Confirmed discrepancy · Long range endpoints disable clipping

`spec/channel.md` §4 promises clipping of an oversized range end. `src/channel/serving.puck:340–351,380–402` ignores a range with more than 18 digits in either endpoint. For a 100-byte object, `bytes=90-1000000000000000000` yields the whole 200 response instead of a clipped 206. Clients may process or buffer unexpected bytes. Specify the digit bound and full-response fallback, or saturate valid oversized endpoint values during parsing. Recommend saturation to preserve clipping without requiring arbitrary-precision arithmetic.

### C3 · Medium · Ambiguity · Size validation differs by publication type

**Contract and behavior.** `spec/channel.md` §§3 and 5 distinguish missing products (409) and invalid records (422). The latter section leaves size validation implicit. `src/channel/serving.puck:555–561,578–600` calls `wrong_size` for heads alone. `src/stub/release.puck:276–283` checks only the numeric form. A validly signed association with a 99-byte image listed as 100 bytes may be stored permanently. Consumers cannot assume the server has checked the size.

**Decision.** Require the same size check for both endpoints or explicitly put it on consumers alone. Recommend checking at publication too because associations are immutable.


## Cloud library

### I1 · High · Confirmed discrepancy · A job limit is not an end-to-end deadline

`spec/identity.md` §2 bounds all work with `Jobs.limit`. `src/std/net/jobs.puck:272–280` sets an absolute deadline. `src/std/net/httprequests.puck:55–70,196–205` checks time at send and retry, but `src/std/net/http.puck:33–34,140–166,251–260` gives connection setup its own timeout and starts a fresh idle timer for each operation. On the native path, a one-second job can start a 30-second connection attempt. The initial clamp on idle time is not recalculated on every read (`httprequests.puck:59–61,91–105`). A sequence of reads can also run past the limit, delaying cancellation and occupying a worker. Propagate the absolute deadline through blocking calls, or recast this as an admission check with separate I/O limits. Recommend the former and tests with a simulated clock for both connect and repeated reads.

### I2 · Medium · Confirmed discrepancy · Cache identity differs from grant scope

`spec/identity.md` §1 includes origin and claims in a single Want. `src/std/net/credentials.puck:85–100,120–128` derives the ordinary cache name from credential name/key, scope, region, tenant and an empty extra field. Origin and claims aren't inputs. Two Wants differing only in origin therefore name one row. The per-request origin check remains separate (416–434). A claims challenge can also force a refresh (`src/azure/entra.puck:622–628`). The caller cannot infer distinct cache entries from distinct Wants. Choose exact Want partitioning (more acquisition and storage) or define provider-specific sharing with a separate destination check. Recommend explicit partitioning by default, and documented exceptions only if a provider needs them.

### I3 · Medium · Confirmed discrepancy · The validity margin depends on the acquisition path

`spec/identity.md` §1 disallows a grant with less than 30 seconds left. `src/std/net/credentials.puck:138–175` requires strictly more than 30 seconds for cached reuse and fallback. Lines 188–208 check presence and compute refresh time for a fresh grant without that cutoff. The fixed provider at 649–664 accepts an unexpired grant with 20 seconds remaining. A job can start with less lifetime than expected. Apply one inclusive minimum to every path, or define a margin for cache reuse alone and separate provider validity rules. Recommend the stated common minimum, with cases for 29, 30 and 31 seconds and no expiry.

### I4 · Medium · Ambiguity · Chains can remember one member

`spec/identity.md` §1 says chains try members in order. `src/std/net/credentials.puck:549–595` can remember the successful member, later asking only that member, and searches at most 64 initially. Both usual chains request this behavior (`src/azure/azure_chains.puck:311`, `src/aws/aws_credentials.puck:1427`). If the second member worked before, making the first available may have no effect on the next lookup. Require a fresh search for predictable precedence, or specify both modes for lower lookup cost. Recommend naming the modes, defining when selection resets and rejecting oversized chains at creation.

### I7 · Medium · Ambiguity · Challenge and transport retries use separate counters

`spec/identity.md` §§1–2 allow up to two further requests after a recognized refusal and also give a transport attempt limit. `src/std/net/credentials.puck:474–495` increments a separate challenge counter without advancing the transport counter. See `src/std/net/httprequests.puck:196–205` for the transport budget. A handled 401 followed by two retryable 503s can lead to a third send after the refusal. A caller can underestimate latency or request count. A single hard cap simplifies budgeting but leaves fewer recovery opportunities. Recommend specifying both counters and an overall maximum per configuration.

### I5 · Medium · Confirmed discrepancy · Request options differ by platform

`spec/identity.md` §2 gives a default agent and a proxy rule for every host outside NO_PROXY. `src/std/net/httprequests.puck:62–68,109–114` omits agent injection and environment discovery on a page, skips discovery for pinned requests and prioritizes lowercase settings. `src/std/net/http.puck:251–256,286` tunnels only nonlocal HTTPS destinations and delegates page traffic to fetch (`src/net/web/net.js:42`). A page and a native program need not send the same headers or follow the same route. Specify native and browser responsibilities separately or require a single transport policy and refuse unsupported configurations. Recommend explicit platform scopes and precedence rules.

### I6 · Low · Missing documentation · Multipart size is configurable

`spec/identity.md` §3 presents 8 MiB as the part size. `src/std/net/storage.puck:53–61,248–286,452–454,480–525` has a configurable threshold, a 5 MiB minimum, automatic growth to bound part count and configurable concurrency. With 16 MiB requested, a 9 MiB buffer takes the single-upload path. A caller predicting request count or memory from the spec alone will be wrong. Define these as caller controls with stated constraints, or require fixed sizes and sacrifice flexibility. Recommend documenting defaults separately from guarantees, with equality and large-object cases.


## Numerical semantics and diagnostics

### A1 · Medium · Confirmed discrepancy · Least fixed-point rank

`spec/arithmetic.md` §3 and `spec/lang.md` §4 Built-ins say the least signed value ranks zero. Arithmetic §2 excludes the most negative fixed64 bit pattern. `src/compiler/checker/ranks.puck:40–58` and the independent generic lowering in `src/compiler/closed.puck:530–545` flip the sign bit. Raw −(2⁶³ − 1) therefore ranks **1**. Also `checker/opens.puck:214–216` accepts fixed32, missing from the language list, and both lowerings widen it first. Relative sorting still works, but a zero-based table indexed by rank could be wrong. Specify order preservation with exact raw mappings or normalize valid domains to zero, changing numeric ranks. Recommend preserving the mapping and explicitly defining the supported domain for both fixed widths.

### A2 · Low · Confirmed discrepancy · A signed saturation example is not a bound

`spec/arithmetic.md` §2 and `spec/lang.md` §4 use “at most twice a” without a sign precondition. The fixed limits and products in `src/compiler/evaluator.puck:40–45,534–548` bound magnitude. With a = −1 and saturated factor 0, the result 0 exceeds −2. A mistaken inequality can invalidate a range argument. Limit the example to nonnegative a or state a magnitude bound. Recommend the latter, |result| ≤ 2|a|, and keep the asymmetric upper endpoint of unit64 explicit.

### A3 · Medium · Ambiguity · What does a FIX code identify?

`spec/arithmetic.md` §§2–3 and `spec/pir.md` §3 cite FIX01–04 and FIX06–08 as refusals. `src/compiler/evaluator.puck:49–59,184–187,545–576,632–635` returns no result on invalid inputs. `src/compiler/interpreter.puck:2010–2012` maps failure of both evaluators to `.refused`. Source diagnostics in `src/compiler/checker/tell_math.puck:22–288` use R codes. No matching FIX strings were found in src. For example, zero division and an invalid shift are distinct on paper but share a generic evaluation failure. Decide whether these are abstract rule identifiers or promised diagnostics. Recommend a rule-to-layer mapping with observable codes, or implement separate tagged failures if tools must consume them. This concerns the reporting contract, independent of whether a check is present.

### A4 · Medium · Ambiguity · Width of integer square root

`spec/arithmetic.md` §3 includes unsigned widths through 256 and describes isqrt without a width limit. `src/compiler/checker/natives.puck:383–392` routes the operation to `checker/wordwise.puck:139–153`, which rejects operands wider than 16 bytes. A u256 operand therefore does not follow the table's apparent general rule. Document a 128-bit upper bound or extend the operation with an exact 256-bit implementation across targets. Recommend the explicit bound unless wider support is needed.

### A5 · Low · Confirmed discrepancy · Draw implementation attribution

`spec/arithmetic.md` §4 ends by attributing simulation draws to Drawn. `src/compiler/drawn.puck:1–14,1019–1066` generates test inputs. The actual random draw is emitted by `src/compiler/checker/draws.puck:219–257` using `src/std/procedural/philox.puck:13–48`. A maintainer following the link to trace a tick would inspect a different generator. Point to the lowering alone or explain the distinction between test generation and simulation. Recommend the latter. No disagreement about Philox constants was found.

## JSON

### J1 · Medium · Confirmed discrepancy · Duplicate handling and cost depend on the destination

`spec/json.md` Input syntax and validation and Limits promise last-wins with repeated_names and bounded work per input name. `src/compiler/checker/derived.puck:677–698` emits a linear scan over all previous Json.Entry values and unconditionally calls `again` on a match (`src/std/text/json.puck:1987–1989`). Structs and maps test the option (derived:729,943). The tree example at `src/std/text/jsontrees.puck:564–578` looks up the last value. Thus {"a":1,"a":2} with the option succeeds for a tree and fails for a list of entries. For n distinct names that list makes n(n−1)/2 comparisons. In the opposite direction, unknown members skipped by `json.puck:1995–1997` use syntax-only pass. Define duplicate semantics for each representation or implement uniform checking with a name index and an explicit memory bound. Recommend consistent last-wins for typed destinations and an explicit syntax-only exception for skipped subtrees if desired.

### J2 · Medium · Confirmed discrepancy · Canonical integer acceptance is not a 17-digit limit

`spec/json.md` Output formats rejects integers with more than 17 digits. `src/std/text/json.puck:1302–1305,1353–1367` compares normalized decimal forms when the short fractional shortcut does not apply. 100000000000000000 is 18 digits but exactly representable in binary64 and unchanged after decimal normalization. The source check accepts it. By contrast the existing example at 1490–1493 rejects 9007199254740993. Consumers following a hard digit cap can disagree about valid signed documents. Choose an explicit length policy or require an exact numeric round trip. Recommend defining representability and spelling separately, and testing powers of ten plus adjacent integers.

### J3 · Medium · Missing documentation · Raw values fail canonical output

`spec/json.md` Types lists Json.Value as any checked value and describes preservation, with no canonical exception. The generated writer calls put_value (`src/compiler/checker/derived.puck:1043`). `src/std/text/json.puck:2126–2130` sets `.kind` whenever canonical mode is active, even for a raw `1`. A request ID that can be echoed normally can therefore prevent signing. Specify the exclusion and the parsed-tree alternative, or parse and canonicalize raw subtrees automatically at extra cost. Recommend explicit rejection, so callers choose the validation and allocation policy.

### J4 · Low · Confirmed discrepancy · Tree writing uses bounded recursion

`spec/json.md` Limits rules out recursion across these APIs. `src/std/text/jsontrees.puck:484–533` calls put recursively on a nested element, with depth bounded by Json.deepest + 1. Even `[[1]]` uses nested calls. This matters when budgeting stack for deeply nested documents. Limit the guarantee to iterative parsing and specify the tree writer's bound, or use an explicit stack for output. Recommend documenting the distinct stack requirements if accepted.


### J5 · Low · Missing documentation · Canonical output can take cubic work

`spec/json.md`, Limits, says canonical output compares each name with every other name. It omits how often this happens. For entry lists and integer-keyed maps the generated writer requests each rank separately (`src/compiler/checker/derived.puck:1161–1166,1213–1224`). `src/std/text/json.puck:2187–2217` scans candidates from the start for each rank, comparing each candidate to all entries. With n distinct names the inner loop runs n²(n + 1)/2 times. At 100 names that's 505,000 iterations before accounting for name length.

A caller assuming one all-pairs pass could substantially underestimate cost. Recommend documenting the cost and considering a search for the next greater name on each pass, trading more complex duplicate detection for quadratic work. A sorted index can be faster but requires storage and a defined allocation failure path.

## Guides and reference data

### D1 · Low · Suspected issue · A 600-tick wait report may be obsolete

**Contract and evidence.** `spec/author.md`, “Mend a world that stopped”, says a script still waiting after 600 ticks can appear in the end report. `src/puckc/why.puck:276–311` and `src/compiler/located.puck:588–619` can identify the current wait. The stop and reporting paths in `why.puck:567–630,691–836` and `src/node/scheduler.puck:2291–2333,3164–3208` do not establish that threshold. The 600 in `src/puckc/ticked.puck:23` belongs to cost estimation. No reporting owner found.

**Impact and decision.** A programmer diagnosing a false condition at tick 601 might wait for a diagnostic that never appears. Identify a producer and a case if the report is supported. Otherwise recommend directing readers to inspect the wait explicitly. That removes a useful reminder if an external reporter exists, so check it first.

### D2 · Low · Confirmed discrepancy · Diagnostic punctuation is not generally tested by Cases

**Contract and evidence.** `spec/words.md`, “Compiler diagnostics”, attributes checks for line breaks and final periods to Cases. `src/puckc/cases.puck:224–285` checks location, code, trust and optional text fragments. The sentence checks in `src/compiler/said.puck:699–715` apply to explanations of rules. A refusal matching a code alone can still pass with an unwanted period.

**Impact and decision.** Contributors can introduce inconsistent messages despite passing cases. Recommend enforcing the style for the primary message at a shared validation point. Alternatively describe the punctuation rule as a manual review requirement, with less tooling and no automated coverage.

### D3 · Low · Confirmed discrepancy · The first sentence can cross a source line

**Contract and evidence.** `spec/words.md`, “Comments”, limits a listing to the first sentence of the first line. `src/compiler/documents.puck:77–114` joins consecutive ordinary lines before finding a newline or a period followed by a space. See `src/puckc/answers.puck:158–159`, `asking.puck:487` and `referring.puck:536–540,759–798`. With `/// Returns the time` followed by `/// in ticks. Other details.`, the summary includes the unit.

**Impact and decision.** Source wrapping affects what authors expect users to see. Recommend specifying the first logical sentence and documenting the separators. Enforcing a physical line instead gives authors a fixed cutoff but can truncate existing descriptions.

### D4 · Medium · Confirmed discrepancy · The recorded checksum does not identify the vector file

**Contract and evidence.** `spec/vectors/xxh3-128/provenance.txt:10` gives SHA-256 `e31f25834de3744e9071985ee6d0f21ee6e8249b5a10d0fd0d724b964a928f34` for the local file. The LF checkout of `values.txt` hashes to `dc06a42936c8cda9d8f0fa3ea10b3633417d1f91b399d99b500c53af40a575d8`. All 377 ordered lengths, eight individual results and the SHA-384 of the concatenated binary results agree with `src/std/hashing/xxh128.puck:402–487`. This comparison does not establish how the text changed or authenticate the upstream source.

**Impact and decision.** A byte-for-byte provenance check fails even though the embedded expectations agree. Recommend independently re-establishing the source and transformation before updating the local checksum. Restoring a verified matching historical file would preserve the old chain of evidence but might undo later formatting or content changes.

### D5 · Low · Confirmed discrepancy · The state table describes a run limit as a per-world tick count

**Contract and evidence.** `spec/states.txt:1,14` says 36,000 ticks per world and records 18,000 for tide. `src/puckc/outcomes.puck:18–25` requests 36,000 ticks with seed 7. `src/node/scheduler.puck:3164–3180` stops the run at the first qualifying world to reach the limit. At 60 Hz and 30 Hz (`worlds/harbor/boats.puck:61`, `tide.puck:41`), 36,000 and 18,000 ticks both span 600 seconds.

**Impact and decision.** A reproducer that forces tide to 36,000 ticks compares different instants. Recommend labeling the run limit in the producer and the record together after W17. Making each world finish the same tick count would change elapsed simulation time, interactions and the reference hashes.

### D6 · Medium · Confirmed discrepancy · Stored timing keys and measurement methods are incompatible

**Contract and evidence.** `spec/times.txt:1–115` records 16 jobs with seven stages, one warmup, seven measurements and a session versus build-cache comparison. `src/puckc/timing.puck:22–25,36–85,119–231,256–346` uses read, check, make, compose and total, seven rounds without the stated separate warmup, and compares original and edited builds under follow. For the 20 jobs selected in this checkout, just 32 of 112 old job/stage keys correspond. If all jobs finish, 80 old keys disappear and 68 new keys lack a baseline.

**Impact and decision.** Even without a slowdown the comparison can return 1. A legacy reader could retain historical reporting but cannot make unlike measurements comparable. Recommend choosing the intended methodology and authorizing a fresh baseline separately, with a schema version. No timings were run.

### D7 · Low · Suspected issue · Ownership of the measured-error checks is unclear

**Contract and evidence.** `spec/best.txt:9–22` and `spec/loops.txt:6–8` refer to error limits enforced by `prices/measured` and `x86/model`. The price models are in `src/compiler/cores.puck:155–219,645–738` and `pipelines.puck:847,1190,1323`. The workloads in `spec/best.puck` and the commands in `src/puckc/prices.puck:26–170` and `measuring.puck` do not identify a current consumer of these two records. The local price comparison reads `prices.txt`. The original probes are unavailable here.

**Impact and decision.** A passing price comparison alone cannot demonstrate that the stated mean error limits hold. Recommend identifying the external check, inputs and invocation if it exists. Otherwise label the claims historical and define a reproducible comparison separately. That costs maintenance but gives contributors a testable criterion.
