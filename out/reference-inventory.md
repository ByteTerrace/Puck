# Reference and distribution audit

The entries group checks by requirement. A section's evidence includes the adjacent declarations, examples and call sites named here. IDs refer to the consolidated report. Source paths starting with a module directory are under `src/`.

## release.md

| Sections | Reviewed claims and evidence | Decisions |
|---|---|---|
| Introduction, §§0–2 | Digest domains, raw keys, canonical signatures, field order, spaces, line termination, sort, names, group size checks. `stub/release.puck:69–297`, `std/crypto/p384.puck:362–370,447–508` including signature form examples, `channel/keys.puck`, `channel/papers.puck:18–43`, `channel/publishing.puck:188–270`, `selector/selector.puck:129–152,308–342`. | R3 |
| §3 | Pin, root, expiry at equality, signature, sequence comparisons, bounded parent walk, size and digest check. `stub/heads.puck:21–132` including expiry examples, `stub/updates.puck:41–119,182–232`, `channel/serving.puck:519–576`. | R4 |
| §4 install, index, round, copy selection | Compared sizes, offsets, saturation, hash order, version, awake/asleep paths, maker and ID, missing, stale and conflicting copies. `stub/installs.puck:21–222,259–325,438–525,577–617`, `std/contracts/identities.puck`, `stub/stub.puck:423–477`. | W04 and L1 on data |
| §4 objects, disk and replacement | Writer locks, retries, first creation vs overwrite, sync order, directory and object recovery. `stub/cas.puck:152–336,366–445,573–777`, `stub/installs.puck:224–325`, `puckc/running.puck:305–356`, `puckc/building.puck` (lacking), `stub/{linux,win}/os.puck` file primitives. | R1, R2 |
| §4 logs, saves, replays | Rotation limits, world locks, autosave and shutdown, checkpoint selection and refusal, inherited snapshots, save reclamation, replay schedule. `stub/terminal.puck:176ff`, `stub/stub.puck:117–202,283–377`, `stub/saves.puck:204–546`, `stub/installs.puck:336–520`, `stub/replays.puck:18–135`, `node/scheduler.puck:336–340,3970–4060,4160–4270`. | R1, R2, W04 |
| §4 selection and trial, §5 | Placement, restart, trial locking, attempt states, backoff and readiness. `selector/selector.puck:27–72,194–342`, `stub/updates.puck:26–60,125–232`, `stub/saves.puck:75–202`, `node/scheduler.puck:3978–4059`. Closure, reuse and trust checks in `channel/channel.puck:344–464`, `channel/publishing.puck:262–333`, `channel/signing.puck:47–76,168–282`, `stub/cas.puck` (may_follow). | R3, R4 |

## channel.md

| Sections | Reviewed claims and evidence | Decisions |
|---|---|---|
| §§1–3 | HTTP framing, size and method errors, wait/ETag, optimistic concurrency, re-publication. `std/net/httpmessages.puck:216–295,495–496`, `puckc/httpconnections.puck:110–150,221–295` and examples, `channel/serving.puck:135–227,269–321,533–576`, `channel/publishing.puck:38–168`. | C1, C2 |
| §4 | Inclusive ranges, object ETags, limits, response handling, timer credits, verified duplicate, sweep and lock. `channel/serving.puck:337–443`, `stub/channeldownloads.puck:72–209,244–328`, `stub/cas.puck:152–284,628–777`, `stub/host.puck:149,214–246`. | C1, C4, R3 |
| §§5–6 | Build key, shader sorting, signature scope, missing objects and conditions, report validation, sequence framing, wait. `stub/release.puck:250–284`, `channel/serving.puck:456–532,578–668`, `channel/papers.puck` (report). | C3 |

## identity.md

| Sections | Claims and evidence | Decisions |
|---|---|---|
| Introduction, §§1–2 | Simulation refusal `cases/refused/E002-net.puck`, credential callbacks, caching, refresh, authorization, retry and discovery `std/net/credentials.puck:40–208,416–496,549–664`, `azure/entra.puck:592–630`, `azure/azure_chains.puck:311`, `aws/aws_credentials.puck:1427`, `tests/nettrials/aws_trials.puck:328–373`. Transport and deadlines `std/net/{trusted,http,httprequests,jobs}.puck`, trusted address and retry examples, `net/web/net.js:42`. | I1–I5, I7 |
| §3 | 12 operations, conditions, multipart thresholds, lanes, ETag and resume files. `std/net/storage.puck:53–114,224–286,325–410,452–572`, `aws/s3.puck`, `azure/azure_blobs.puck`, `tests/nettrials/blob_stand.puck`. | I6 |
| §§4–6 | Cache persistence, wipe, job lifetime, system and browser restrictions. `std/net/credentials.puck:244–405`, `std/net/jobs.puck:121–131,240–258,352–390`, `std/memory/arenas.puck:506–571`, `std/net/surroundings.puck:14–67`, `net/native/{native,tls,ciphers}.puck`, `net/web/{page_side.puck,net.js}`, `azure/entra.puck:222,335–344`, `tests/nettrials/aws_trials.puck:187–231,525`. No live services. | I5 |

## arithmetic.md

| Sections | Claims and evidence | Decisions |
|---|---|---|
| §1, §2 formulas | Scale, exclusive endpoints, exceptions for untyped constants and lanes, exact intermediate limits and error reporting. `compiler/checker/{fixed,formulas,planning,numbers,tell_math}.puck`, `compiler/evaluator.puck:40–64`, `cases/lanes-of-formulas.puck`, `cases/refused/R016-*.puck`. | A2, A3 |
| §2 stored operations and conversions | Scalar saturation, negative divisor, root threshold, lane and width rules, bit conversions, decimal parsing and rendering. `compiler/evaluator.puck:132–187,523–661`, `compiler/verifier.puck:610–649`, `compiler/shader_math.puck`, `std/text/texts.puck:1622–1924`, `std/text/decimals.puck:215–347,444ff`. | A3 |
| §2 turns, vectors, rotations | Quarter turns, normalized components, zero vector, quaternion order and opposite-axis tie. `std/maths/angles.puck:136–186`, `std/maths/rotations.puck:96–176`, `compiler/evaluator.puck:648ff`, `cases/rotations.puck`. Display interpolation differs from simulation, see P09. | P09 |
| §3 | Width, narrowing, wrap and saturation, shifts and rotates, signed division, wide products, bit counts, CRC, rank and hashing, carry and borrow. `compiler/checker/{wordwise,hash_steps,ranks,opens,natives}.puck`, `compiler/closed.puck:440–550`, `compiler/evaluator.puck:132–187,523–646`, `cases/{double-width,turned-words,carries-side-by-side,tables}.puck`. | A1, A3, A4 |
| §4 | Salt and key input order, little-endian words, Philox constants, examples, round and counter selection, boundary fault and receiver numbering. `std/contracts/origins.puck:9–27,61–67`, `std/procedural/philox.puck:13–49`, `compiler/checker/draws.puck:55–96,156–173,219–257`, `compiler/checker/plays.puck:278–280`, `node/plans.puck:1000`, `compiler/replays.puck:314`, `cases/{draws-in-parts,renamed-scripts-that-draw,scripts-that-draw}.puck`. | A5 |

## json.md

| Sections | Claims and evidence | Decisions |
|---|---|---|
| Four programs, input and errors | Compared example types and lifetimes with `std/text/json.puck:147–197,526–535,789–837,930–1149,1501–1973`, `jsonrooms.puck:13–98`, `jsontrees.puck:60–178,564–578`. `cases/json-suite.puck:29–75` accounts for 316 entries plus two constructed cases. `cases/json-constants.puck:9–24`, `spec/vectors/levels.json` and `design/measuring/json/small.puck` are the companion examples. | J1 |
| Numbers and types | Integer, fixed point, binary32 and binary64 conversions, range after rounding, types, mapping names, defaults, constraints and custom hooks. `std/text/decimals.puck:43–350,435–448,705–797`, `compiler/checker/derived.puck:147–211,541–749,872–965,1009–1280,1349–1421`, `cases/json-{types,rooms,agrees}.puck`. | J1–J3 |
| Output and limits | Writer capacity, streaming, depth, syntax versus typed checks, canonical names and numbers. `std/text/json.puck:147–155,1174–1377,1490–1493,2126–2144,2186–2221`, `std/text/jsontrees.puck:484–533`, `std/text/jsonrooms.puck` (Pieces), `compiler/checker/derived.puck:1150–1224`. | J1–J5 |

## README.md, author.md and words.md

| File and sections | Reviewed claims and evidence | Decisions |
|---|---|---|
| README, component boundaries and conventions | `std/pens.puck:11–65,129–152`, `std/readers.puck`, `std/contracts/blueprints.puck:293–345,464–477`, `std/contracts/layouts.puck:94`, `compiler/layout_writer.puck:32`, `stub/pkm.puck`, `std/contracts/origins.puck`. Checked digest names, little-endian packing, tags, byte lengths, file prefixes, alignment exceptions and connections to ABI, plan, layout, input and presentation. | W08–09, W14 |
| author, setup and ferry | Checked seed paths, reuse and proof mode in `puckc/{checks,shelves,workspace}.puck`, `compiler/kept_trials.puck` and `puckc/README.md`. Verified eight tick arithmetic, device axes and state bounds against `std/input/gamepads.puck:49`, `compiler/checker/{fixed,passes,sampling}.puck`, `spec/lang.md` §§1–4. | — |
| author, live change, headless, stopped world | `puckc/running.puck:226–250,611–661,743–762,869–897,1027–1137`, `node/scheduler.puck:2148–2173,2291–2333,2365–2385,3164–3181`, `puckc/why.puck:276–311,567–630,691–836`, `compiler/located.puck:588–619`, `spec/plan.md` §4. | D1 |
| words, messages and comments | `compiler/said.puck:49–53,125–127,239–250`, `compiler/{sessions.puck:2917–3015,excerpts.puck:249–296,documents.puck:69–114}`, `puckc/{cases.puck:224–285,messages.puck:79–89,178–215,asking.puck:487,answers.puck:158–159,referring.puck:536–540,759–798}`, `stub/terminal.puck`. Distinguish authoring recommendations from enforcement. | D2, D3 |

## Read-only files and vectors/README.md

Reviewed the following as fixtures and records. No timed run, historical hardware reproduction, regeneration, upstream download or suite was performed. The linked data guide explains how the files relate. Raw empirical observations are not interchangeable with runtime guarantees.

| File | Coverage and source | Decision |
|---|---|---|
| vectors/levels.json | Both rows, escaped name, default seed, 2-dimensional bounds and unsigned maximum vs `spec/json.md`, `cases/json-constants.puck`, `compiler/checker/derived.puck`. | — |
| vectors/xxh3-128/values.txt and provenance.txt | All 377 lengths compared with the seven ranges at `std/hashing/xxh128.puck:460`, all eight explicit results matched, aggregate binary SHA-384 matched lines 461–487. Compared recorded SHA-256 to the exact local file. Input construction at 402–415. No retest of upstream v0.8.3 or the historical retrieval. | D4 |
| states.txt | 15 rows. Names compared with worlds and price rows. Generator `puckc/outcomes.puck:18–25,64–137`, stopping rule `node/scheduler.puck:3164–3180`, harbor rates. | D5, W17 |
| times.txt | 112 rows in 16 jobs. Compared all stages with `puckc/timing.puck:22–25,36–65,70–85,119–199,204–231,256–346` and its threshold and parse examples. | D6 |
| prices.txt | 1,545 entries including 16 world estimates. Header, keys, marks, units and unknown bounds vs `puckc/{boards,prices,ticked,codes}.puck`, `compiler/{call_times,workloads}.puck` and budget §2. No cost recomputation. | W03, L13 |
| best.txt and best.puck | 174 rows, 81 functions and 81 workload blocks. Compared identified code names with workload declarations, including Random → chance wrappers, and comments about missing probes, processor and model metadata. `compiler/{cores,pipelines,listing,costs}.puck`, `puckc/{measuring,prices}.puck`. | D7 |
| loops.txt | 103 three-line records in nine groups (store, carryless multiply, register transfer, conditional move, store forwarding, jump, mixed instructions, clamp and Cells). Checked record structure, `compiler/cores.puck:148–219,645–738`, `compiler/pipelines.puck` and sources in worlds/cells. | D7 |
| lanes.puck | 4 functions and 14 workload declarations, masks, overlapping stores, tail and shifted elements. `compiler/{abreast,lane_trials,pipelines}.puck`, `std/maths/bigintegers.puck`. | — |
| longloops.puck | 13 functions, 24 workloads. Length and position sampling, reductions, copies and termination vs `compiler/abreast.puck`, `compiler/loops.puck`, `std/procedural/splitmix64.puck`. | — |
| recorded.puck | 7 functions, 6 workloads. Word and byte push and fill, 1,024 and 512-call stretches, length tables, replay vs `std/collections/lists.puck`, `std/memory/{supplies,views}.puck`. Original instrumented run unavailable. | — |
| reversals.puck | 4 functions, 6 workloads, three widths, both size regimes, `std/memory/views.puck` reverse and SplitMix64 input generation. | — |
| shapes.puck | 67 functions, 72 workload declarations. Branch, dependency, instruction, store and division shapes vs `compiler/cores.puck:219`, `compiler/pipelines.puck:847,1190,1323`, `puckc/measuring.puck`. | — |
| signedloops.puck | 11 functions, 20 workloads. Short/long ranges, signed add, reduction and product vs `compiler/{abreast,lane_trials}.puck`. | — |
| widths.puck | 14 functions, 19 workloads. Widening, truncation, shifts and mixed widths vs `compiler/{abreast,selection,evaluator}.puck`. | — |
