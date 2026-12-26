## W01 · Medium · Confirmed discrepancy · No aggregate longest-tick calculation in composition

`spec/budget.md` §2, “Reading an estimate”, attributes to the composer a sum over instance ticks, potential askers and deferred answers. `src/compiler/composer.puck:438–469,928–935,1002,1205–1269` aggregates stack maxima, five operations per pass and memory requirements. No tick-cost accumulator or cost model call is present. `src/std/contracts/blueprints.puck:277–294` serializes timing targets only, consistent with §1. `src/node/scheduler.puck:3093–3193` uses observed work.

For an immediate answer with four askers, the composer budgets four question records but supplies no corresponding four-call time estimate. A developer can't use this to assess a timing target. Either implement and expose an advisory model with defined costs for variable paths, or remove the aggregate claim and document the separate per-function model. Recommend the latter unless a consumer needs a whole-tick estimate. No plan format change would be needed.

## W02 · Low · Missing implementation or unspecified consumer · Outside-pool memory

`spec/budget.md` §6 prescribes subtracting committed pool bytes from Windows `PrivateUsage` or Linux `Private_Clean + Private_Dirty`. `src/node/scheduler.puck:407–455,3869–3963` and `src/stub/host.puck:342ff` manage pools. No matching collection or subtraction was found in `src/stub/{win,linux}/os.puck`, node, compiler or tools. An external measurement process is possible.

For 100 MiB private usage and 60 MiB committed, the rule predicts 40 MiB, with no identified interface for observing it. Decide whether this is advice for external profiling or an engine metric. Recommend labeling it as an external estimate with measurement timing and scope. Implementing counters would improve observability at a platform-specific maintenance cost.

## W03 · Medium · Confirmed discrepancy · Loop model uses elements and a wider sample range

`spec/budget.md` §2 says an unknown loop length is modeled at 100, 200 and 300 iterations. `src/compiler/priced.puck:417–469` and `src/compiler/costs.puck:39–42` choose element counts and switch to 25,600, 51,200 and 76,800 elements to fit the slope when an iteration consumes multiple elements. `src/compiler/call_times.puck:62–83` distinguishes the fits. See `src/puckc/README.md` on “by 64” and `spec/prices.txt` on “turn by 128”.

A 64-element iteration requires 400 iterations for the first wide sample. Using the stated counts to reproduce a listing can give a different slope. Recommend documenting the two sampling regimes and units. Enforcing a fixed iteration count instead changes existing estimates and comparison baselines.

## W04 · High · Missing failure contract · Replay can substitute empty data for a recorded digest

`spec/input.md` §§2–3 and `spec/lang.md` “Data” require the same bytes for replay. `spec/release.md` §4 specifies the store's data file and replay checks but does not specify failure handling for unavailable recorded objects. `src/stub/stub.puck:423–454,459–479` loads the current data list. `src/node/scheduler.puck:1552–1582,1934–1943,2081–2082` opens only that table, applies recorded routes and supplies an empty view on a digest miss. `src/node/inputs.puck:52–59,177–185` checks the index and copies the digest. Replay need not find the bytes even if the object exists in the store.

In `cases/given-data.puck` a map containing `#..#` yields two walls. Remove its entry from the boot list before playback and the same route can yield zero walls. The chain still commits to the recorded digest, not what the tick read. Recommend resolving every nonzero digest by content and refusing replay or resume before an affected tick if unresolved. That may require retaining older objects. Alternatively require explicit external provisioning and reject any mismatch. Either choice should distinguish absent data (zero route) from missing required objects. This concerns playback of sealed routes, separate from the live data-change policy.

## W05 · High · Confirmed discrepancy · Duplicate questions can pass replay validation

`spec/input.md` §2 requires unique (function, asker) questions in decision order. `src/node/inputs.puck:39–132,265–287,290–314` checks each question's indices and payload but never tracks previous pairs. The lists before and after it do check uniqueness. `src/node/plans.puck:766–774,1041–1058` can execute two successive numbers on the same occupied immediate row. `src/node/scheduler.puck:1934–1973` feeds this validator on playback.

For a two-row immediate export, two valid questions for row 0 numbered 8 and 9 fit the space for two distinct rows. A state-changing answer can run twice in a tick. Equal-number replays may suppress the second call but still accept noncanonical bytes. Recommend tracking seen rows across all functions while preserving decision order. This costs bounded scratch space. Permitting repeated rows would require redefining answer retention, ordering and the input budget.

## W06 · Medium · Confirmed discrepancy · The v1 plan target list omits WebGPU

`spec/plan.md` §2 lists target 1 (SPIR-V) in v1. `spec/frame.md` §4 and `spec/web.md` §6 include 2 (WGSL). `src/puckc/builds.puck:1247` selects a target, `src/compiler/composer.puck:1015` writes that one frame program, and `src/node/plans.puck:243–245` rejects more than one or a mismatch. `src/gpu/web/card.puck:82` selects 2, defined and exercised in `src/std/contracts/frameprograms.puck:9,104–112`.

A third-party reader following the plan table might reject a valid web plan or produce a sorted list containing both programs that neither node accepts. Recommend specifying zero programs for headless plans and one platform-specific program otherwise, with both target values. Supporting portable multi-target plans would require changing readers and deciding how unused programs affect hashes.


## W07 · Medium · Ambiguous layout contract · Ordering inside the world block

`spec/layout.md` §6 says to sort each group in `_world` by key. Its ask field keys use the target world and export, while `spec/plan.md` §2 gives asks the port key. `src/compiler/composer.puck:255–257,562–613,679–702` sorts ports by their declared names before generating field keys. It appends `data_<name>` after the answer rows. `prev_` shadows are readable (`src/node/scheduler.puck:2032–2038,2078–2080`) but no corresponding emission was found in `Composer.furnish`. The placement of data relative to shadows isn't specified.

If ports `a` and `z` ask `W.z` and `W.a` respectively, the declared names and generated keys order those fields differently. This changes offsets and hashes. Recommend specifying the existing sort key for each group, the data prefix and position, and whether shadow fields are reserved. Sorting by generated identity instead may make port renames less disruptive but changes existing layouts.

## W08 · High · Confirmed discrepancy · Restore accepts nonzero padding in a pool header

`spec/layout.md` §§3, 7–8 require zero padding throughout state. For a one-slot pool, `src/std/contracts/measures.puck:118–143` places occupancy at 0–7, generation at 8–11 and the pool number at 16–23. Bytes 12–15 are padding. `src/std/contracts/layouts.puck:132–134,638–648,687–711` advances its covered range across the entire header. The specific pool checks cover live bits, generations and child numbering, leaving that gap unchecked. `src/node/scheduler.puck:3690–3702,3718–3733` delegates each block's value validation to this code.

A nonzero byte at offset 12 can pass the layout check while changing the fingerprint. The outer SHA-256 and saved state fingerprint still have to match, so this is a canonicality gap, not evidence of undetected storage damage. Recommend checking the generation-to-number padding explicitly. Defining those bytes as unconstrained would weaken identical-state hashing.

## W09 · Medium · Confirmed discrepancy · Compiler and node accept different layout encodings

`spec/layout.md` §§4–5 require unique structural types in first post-order, valid keys, and maximal nonzero default runs. `src/compiler/layout_writer.puck:176–207,490–535,620–656,683–743` checks keys and can regenerate a descriptor to check canonical form. `src/std/contracts/layouts.puck:137–178,257–415,665–678` checks sizes, dependencies and extent but omits some canonical checks. `src/node/scheduler.puck:748–768` opens the descriptor with the latter reader.

For a zero-initialized byte field, a literal default run containing one zero writes the same value as no run. The node can open both byte sequences, with different layout names and unnecessary migrations. Recommend agreeing where canonical validation is mandatory and testing both readers with shared invalid fixtures. Requiring canonical bytes at every boundary raises load cost. Validating once before publication is cheaper but would require a clear trust boundary and guarantees for local plans as well.

## W10 · High · Ambiguity · Joint edits can diverge after their first ticks

`spec/plan.md` §4 promises atomic switching for co-edited worlds and says a failed first tick rolls back the switch. `spec/input.md` §6 says that releases offered together all refuse if one refuses. `src/node/scheduler.puck:2461–2501,3330–3355` coordinates preparation and migration of live edits. Scheduled offers use a per-world path (2506–2519, 3759–3763). After execution, `end_tick` and `fail_tick` (2147–2166, 2291–2333, 3164–3175) commit or revert first ticks independently.

Suppose A and B both change a question layout. Migration succeeds for both, then B faults on its first new tick. A keeps its new layout while B reverts and stops. The pair can no longer communicate normally. Decide whether the transaction ends at migration, or includes each first tick and its externally visible effects. Recommend explicitly limiting atomicity to preparation and migration for live co-edits and defining recovery for peers of a stopped world. All-or-none first ticks would need staging for state, published frames, answers and chain entries, potentially across different rates. Clarify whether independently scheduled offers count as co-edits.

## W11 · Medium · Confirmed discrepancy · Migration control-flow bounds are incomplete

`spec/plan.md` §6 prohibits nested `repeat` and an `unless` that escapes the repeated body. `src/std/contracts/migrations.puck:59–108,145–190,205–222,247–292` uses extra iterations (`count − 1`) to detect nesting, and checks a positive skip but not its target against the enclosing body. Both `src/node/plans.puck:408–431` and `src/std/contracts/blueprints.puck:257–266` use this decoder.

A one-iteration outer repeat has zero extra turns, so an inner repeat can be read as top-level. A false `unless` in the last place of a repeat can skip the next operation outside the loop. This can change which state a noncanonical migration produces. Recommend validating all skip and body extents before running the program, including count 1 and the last operation in a loop. Specifying nested loops instead would need a different execution model and a bound on total work.

## W12 · Medium · Missing limits · Composition and loading have different capacity limits

`spec/plan.md` §2, `spec/budget.md` §§2,5 and `spec/layout.md` §§2–4 describe variable-length lists and nested types. The compiler permits extra pools (`src/compiler/worlds.puck:1346–1438`). `src/stub/plan.puck:99–134` rejects over 65,536 blocks, 256 targets or 64 pools. `src/node/scheduler.puck:710–752` also bounds plans to 16 MiB and layout type storage to 1,048,576 entries. `src/std/contracts/layouts.puck:88–92,257–415,420–434` caps nesting at 16 and fact terms at 4. `src/std/contracts/measures.puck:9–15,135–143` caps a pool at 2²⁰ slots and values at 2³¹ − 1 bytes. These differ in scope from generic type nesting (`src/compiler/checker/types.puck:162` and `src/compiler/pir.puck:38`) and draft type counts (`src/compiler/layout_writer.puck:57`).

A node budget with the five required pools and 60 additional named pools can pass the declaration logic and exceed the stub parser's limit. Deeply nested state may fail later than ordinary types. Recommend agreeing on producer limits for portable plans and diagnosing excesses before writing them. A separate table of implementation limits would permit future growth but leave producers responsible for selecting a compatible target.

## W13 · Medium · Suspected stale contract · Function-body digest has no identified consumer

`spec/plan.md` §1 says a body digest covers the module name, LF, printed PIR including push block and callees, and links `src/compiler/images.puck`. That module's `digest` and `signature` (220–233) name bytes and ABI signatures. The identifiable function cache key uses structured rows (`src/compiler/code_keys.puck:148–233`, `src/compiler/kept_steps.puck:120–153`) and references separately (`src/compiler/reached.puck:225–239,319–326`). `src/compiler/sessions.puck:1205–1231` prints merged PIR for another purpose. No path producing the stated concatenation was found.

A tool hashing a listing as described cannot reproduce a function cache key. Recommend identifying any independent consumer before deciding whether to retain a separate digest protocol or remove that statement. Conflating it with the cache key would freeze private compiler serialization details.

## W14 · Medium · Confirmed discrepancy · Plan validation depends on the reader

`spec/plan.md` §§2 and 7 prescribe canonical bytes and error classes and refer to `Plan.Validate`. `src/std/contracts/blueprints.puck:297–345` handles shared serialization, `src/stub/plan.puck:65–112` extracts a subset, and `src/node/plans.puck:215–254,457–495,519–545` does cross-record checks. There is no single validator of that name. The node classifies a truncated final budget with the original declared lengths as `plan_rest` (`PLN99`), while truncation in the sim section gives `plan_cut` (`PLN01`). The stub skips the reserved header word at offset 28, and the node checks it. At `src/node/plans.puck:534` sentinel targets skip graph validation without checking their zero ordinal.

Tools can disagree on which bytes constitute a plan and what diagnostic to show. Recommend a shared conformance matrix covering the full reader, subset reader and composer, plus an explicit precedence for truncation versus noncanonical lengths. A single full parser reduces drift but increases launcher footprint. A documented subset is viable if every path to execution has a full check first.


## W15 · High · Confirmed discrepancy · Replay can send datagrams

`spec/input.md` §9 promises that replay sends and needs no datagrams. `src/stub/stub.puck:111–149,234,286–298,438` accepts `--play` and `--network` together and passes the flags on. `src/node/scheduler.puck:1934–1949` skips network receipt during replay. But an uncounted replay with no live standalone world can be in front (2826–2857). A successful tick then calls `stage_of`, which checks the network flag and export size but never the recording (2147–2185). The native send paths open and use a socket (`src/os/linux/datagramsockets.puck:42–63` and `src/os/win/datagramsockets.puck:52–73`).

For example, replaying a recorded request in `cases/seat-with-arrays.puck:9–17,32–38` can send another reply to a live peer on the same machine. Recording input isolates simulation from new traffic but currently permits repeating an external effect. Recommend suppressing sends and port binding for replay worlds, with tests for mixed live/replay launches. Rejecting the combination of flags is simpler but disables networking for the live worlds too.

## W16 · High · Ambiguity · Who validates authority transfer?

`spec/input.md` §4 requires the owner to sign epoch 0 for tick 1 with two zero digests. For each later epoch the previous holder must sign for the next tick, last checkpoint and previous lease. `src/channel/channel.puck:38,82,215–244` accepts a key and body. `src/channel/papers.puck:150–172` checks tag and size, then appends the signer and signature. There is no owner, previous lease or checkpoint input for checking continuity. A repository search for the tag, lease references and signer calls found no lease consumer. Local restore takes the epoch and chain from a checkpoint (`src/node/scheduler.puck:3538–3592`), as §4 expressly allows.

For example, the signer accepts a well-sized epoch-0 body beginning at tick 2. Successful signing alone does not establish who may advance the world. This is a protocol boundary question, with no evidence that local resume accepts such a lease. Recommend specifying where the chain is validated and how a receiver rejects conflicting handoffs before claiming support for authority transfer. An external verifier keeps the local launcher simple but needs a defined interface. A repository verifier can share fixtures with the signer but needs trusted owner and predecessor data.

## W17 · Medium · Confirmed discrepancy · Which worlds count toward a fixed run?

`spec/input.md` §5 says the first world to reach the count ends a fixed run after that instant. `src/node/scheduler.puck:959–961,3165–3180` tests the ticks since resume and excludes `is_started()` worlds. A nonzero maker denotes a started world (`src/std/contracts/identities.puck:125`) unless playing a recording. This excludes live worlds started through both `new` and keyed questions.

A 60 Hz parent can start a 120 Hz child with a long-running script. The child may complete 100 ticks before the parent does, yet the run continues. The stopping rule changes which states benchmarks compare. Recommend counting standalone worlds and replays only, so dynamic spawning cannot shorten a measurement. Counting all worlds instead matches the current wording but makes the stopping instant depend on spawn timing. Either way, specify the baseline after resume.

## W18 · Medium · Confirmed discrepancy · Counted runs admit custom seats

`spec/input.md` §7 reserves other seat types for recordings (`NOD03`). `src/node/seats.puck:28–36` checks supported device layouts, but its only caller at `src/node/scheduler.puck:735–739` skips this check for nonzero `--ticks` even without a recording (277). The diagnostic (`src/node/refusals.puck:78`) mentions only playback.

A plan like `cases/written-zeros.puck` uses a custom `Stick` seat. It can pass this check in a counted run and fail in ordinary play. Passing a fixed run therefore does not establish live device compatibility. Recommend deciding whether headless counted runs intentionally support synthetic zero input and stating that distinction in both the reference and diagnostic. Enforcing the same seat checks everywhere makes counted runs more representative but limits custom-seat trials.

## W19 · Medium · Missing limits · Exported arrays can pass the type check and lose data

`spec/input.md` §8 gives a sound rate of 8,000–192,000 sample pairs per second, a command table and per-place haptics. `src/compiler/worlds.puck:821–837` checks the array element type with a prefix test, without checking these lengths (see `cases/refused/W018-1.puck`). `src/node/stages.puck:13–17,46–52` discards a tick with more than 4,096 stereo samples or insufficient ring space. `src/node/seats.puck:54–72,94–98,203–238` uses at most 128 binding rows (`src/std/input/bindings.puck:30`), indexes haptics by place within the seat and substitutes at-rest effects when missing.

A 10 Hz world exporting 4,800 pairs per tick meets the stated 48 kHz rate but produces silence. A binding in row 129 has no effect. Multiple seats can alias effect index 0. Recommend defining portable limits, how seats map to effects and overflow behavior. Check static shape errors during composition. Keeping best-effort truncation permits more plans to run, but authors need diagnostics to distinguish invalid requests from unavailable devices.

## W20 · High · Confirmed discrepancy · One world's ticks can keep another world's haptics running

`spec/input.md` §8 promises that a world's effects end 250 ms after its last tick. `src/node/scheduler.puck:2196–2214` calls the request path for each world with players. `src/node/seats.puck:203–238` preserves effects for players whose focus is elsewhere and republishes all four entries. `src/std/input/inputrequests.puck:12–16,39–59` updates a single timestamp for the entire array. The example at 62–72 tests one publication and timeout.

If player 0's world stops while rumbling and player 1's world keeps ticking, the latter can repeatedly refresh the old effect. `src/node/scheduler.puck:2301` clears request flags for a stopped front world, without clearing that entry. Recommend tracking the last update per player or device, resetting on reassignment, and testing two worlds with different tick rates and stops. Clearing all effects on any stop is simpler but interrupts unrelated players.

## W21 · Medium · Ambiguity · Socket ownership when the front world changes

`spec/input.md` §9 grants networking to the front world and describes delivery since its previous tick. `src/node/stages.puck:27–29` keeps one socket per node. `src/node/scheduler.puck:1301,1946–1949,2159,2182–2185` changes the front world, reads before its tick and reconfigures the socket only on a later send with an export. The native implementations (`src/os/linux/datagramsockets.puck:20–47,66–89` and `src/os/win/datagramsockets.puck:27–58,76–106`) retain the socket until port or scope changes. A zero port or failed bind suppresses output as well as receipt. Counted runs skip the entire send path.

A new front world with a datagram seat can receive queued traffic for the previous world's port before requesting its own. If it has no export, the old socket can remain open. Recommend defining ownership across focus, transfer, plan change and loss of the export, closing or detaching the socket before a different world's first receive. This can drop pending replies. A shared endpoint preserves them but needs an explicit delivery and filtering contract. Also specify the behavior of zero or unavailable ports and counted runs.


## W22 · Medium · Confirmed discrepancy · First or last eight timed presses

`spec/input.md` §7, “Player input for each tick”, specifies the last eight presses in `PlayerDevices.State`. `src/std/input/devices.puck:376–405,933–953` appends changes in event order, walks forward and stops adding presses at eight. `src/std/input/playerdevices.puck:43–44,97–107` provides the capacity and earliest-first accessor. `src/node/seats.puck:151–166` embeds this record in the sealed input.

For nine distinct key presses between ticks, the timed list includes keys 1–8 rather than 2–9. The separate key bitset can still show key 9. Recommend choosing explicitly which end to retain before relying on this record for ordered combos. Keeping the earliest eight preserves existing recorded behavior. Retaining the latest eight preserves the specified most recent action but changes live input and future recordings.

## W23 · Medium · Confirmed discrepancy · Device numbers can follow a slot

`spec/input.md` §7 says device numbers persist whenever the device returns. The gamepad assignment at `src/std/input/devices.puck:318–340` relies on those numbers. While `src/std/input/gamepadreports.puck:127–135` can use a reported name, XInput sets the number from the slot index (`src/os/win/wingamepads.puck:663–676`). In a browser it is 100 plus the gamepad index (`src/stub/web/page.js:268–283` and `src/os/web/webinput.puck:168–181`). `spec/web.md` §7 acknowledges that identical devices cannot be distinguished after a reload.

If two controllers disconnect and return with exchanged indices, the physical controllers can follow different players. Recommend spelling out the scope of each backend's identity and providing explicit player reassignment when identity is unavailable. Requiring persistent IDs across reconnects would exclude devices whose backend supplies only an index.

## W24 · Medium · Ambiguity · Event loss and partial device reports

`spec/input.md` §7 permits dropping ordinary events on a full ring but calls for driver recovery with the next report. `src/std/input/devices.puck:85–92,218–240` rejects one event at a time. `src/std/input/gamepadreports.puck:50–95` updates the reported gamepad state only on successful enqueue, but lines 251–277 enqueue the five motion pairs independently and ignore failed writes. `src/os/web/webinput.puck:104–109,143` also ignores failure on blur and leave. `src/node/scheduler.puck:4042–4048` depends on the reader observing leave to expedite a save. Compare the explicit retry for size and close on Windows (`src/os/win/win.puck:508–512`).

With two free entries, only the first two motion pairs can be delivered. A full ring can also drop the page's last leave request. Specify which reports may be incomplete, what is retried and how priority events survive overflow. Recommend reserving a complete motion report or dropping it as a unit, and latching lifecycle events separately. Documenting all streams as lossy is cheaper but makes stale input and a missed final save possible.

## W25 · High · Confirmed discrepancy · Late fallback can bypass coordinated rollback

`spec/input.md` §4 requires a world falling back to `older` at launch to bring later peers back one save. The separate wake rule for sleeping keyed worlds in §5 allows peers to retain their answers. For an ordinary live launch, `src/node/scheduler.puck:3486–3530` allows a world to retry a transient failure for 15 seconds. `agree` at 4310–4338 skips a retrying world without children when `--ticks` is absent (see `has_started` at 3045–3052), considers only prepared worlds for rollback and sets `node.agreed` at 4373. The worker calls it only while that flag is false (4568). `starts_together` and `start_boot` at 2690–2732 can admit the late world after the others have ticked.

Suppose A and B saved together. A's latest checkpoint is temporarily busy. B starts. A's retry reveals damage, so A restores its previous save. The agreement check has already finished. B retains state that may depend on a transfer A no longer remembers. Recommend waiting for every participating world's restore outcome before allowing any live ticks, even if that delays startup by the retry interval. If prompt startup matters more, prohibit late fallback into a running group and explicitly defer that world until coordinated restart. This is distinct from loss of an index entry during a save.


## W26 · High · Confirmed discrepancy · Replay skips tick-number checks across a switch

`spec/input.md` §§2–3 require contiguous tick numbers starting at 1 and the expected nonzero successor (`INP11`), including when switches are supplied separately (`spec/release.md` §4). `src/stub/replays.puck:73–88,121–135` walks the recording but skips each eight-byte tick number. `src/node/inputs.puck:292–315` checks a range. Its only caller, `src/node/scheduler.puck:3564–3568`, excludes the prefix covered by the checkpoint and stops before the first scheduled switch. The switch paths at 2505–2519, 3416–3432 and 3637–3664 never check another range. At 1933–1941 and 1970 the scheduler writes the expected tick and copies only the lists. `Inputs.check` (`src/node/inputs.puck:133–143`) therefore compares the reconstructed number. The stub also classifies any reserved flag bit as a switch (`INP21`) instead of a flags error (`INP02`).

Consider two structurally valid records numbered 1 and 9 with a compatible switch scheduled for tick 2. The first passes the initial check. The second supplies its lists to tick 2 and the chain commits to that reconstructed tick. An incorrect number in the skipped prefix before a checkpoint is also missed. Recommend checking the original sequence and reserved bits on the existing whole-recording walk, then checking payloads against the active plan at the point of use. Checking raw headers only immediately before each tick avoids startup work but leaves skipped records unchecked and can discover a malformed suffix after play begins. Include switched, resumed and no-switch cases.
