## P01 · Scope of unwind verification · Low · Ambiguity

**Contract and observation.** spec/executables.md §1 says both tables are checked at every instruction. src/compiler/emitter.puck:709,790–811 calls Unwound.Trial.holds only for placed notes with nonzero size and a known incoming state. src/compiler/unwound.puck:286–315 reconstructs the two frames there. An unreachable nonempty note with before[i] == 0 bypasses the comparison. The static predicate is confirmed. Whether every emitted instruction has a reachable note is a separate question.

**Consequence and choice.** An implementer cannot infer whether dead machine code must also have independently validated metadata. Require validation of all emitted bytes that start instructions (needs an expected frame for dead paths), or require all reachable instruction boundaries and show the emitter covers them. Recommend the latter with an explicit coverage assertion for multi-instruction notes.

## P02 · ELF version indices can exceed the encoded field · Medium · Confirmed discrepancy at the writer boundary

**Contract and observation.** spec/executables.md §§1–2 assigns distinct library/version pairs sequential numbers from 2. src/compiler/executables.puck:20–26,184–190 accepts up to 2^20 imports. src/compiler/elf.puck:115–116,261–285,370–375,533–550 numbers pairs in u32, clamps the version record index to u16 and writes only the low two bytes of the symbol's index. No representability check appears at this writer boundary. For 65,535 distinct versioned symbols with distinct versions, the last pair needs index 65,536. Its two encodings become 65,535 and 0. This is a constructed writer input, not a reproduced build.

**Consequence and choice.** Distinct imports can lose their required version, even while the mapped size fits. Restrict the accepted set and reject excess pairs up front, or split an executable into separately linked components, at significant complexity. Recommend rejecting before emission after establishing the usable ELF index range, including reserved values. Include the function and import count limits when defining that envelope.

## P03 · Unwind record validation stops at the header boundary · Medium · Ambiguity

**Contract and observation.** spec/image.md §2 requires version-1 UNWIND_INFO in const and lists invalid unwind tables under PKM09. src/compiler/images.puck:295–313 uses Unwinding.describe to emit the records. src/stub/pkm.puck:158–183 checks row ordering, ranges, alignment and space for the first four bytes only. src/stub/map.puck:122–131 passes the rows to the OS. Changing the version in an otherwise present four-byte record does not change the parser's result.

**Consequence and choice.** Producers and independent readers can disagree about which defects must be diagnosed before registration. Require the stub to validate the complete record and its chains, increasing loader complexity, or specify the parts guaranteed by the producer separately from the checks required at load time. Recommend an explicit split with at least version and record extent checked before registration.

## P04 · Mapping failure statuses overlap · Medium · Ambiguity

**Contract and observation.** spec/image.md §6 assigns OS allocation/store read failure to 100, absence or verification failure to PKM20 and insufficient code pool space to 101. spec/budget.md §5 includes commit failure in BUD04. src/stub/host.puck:239–254 returns PKM20 for every failed plan open, including a store failure. src/stub/map.puck:65–73 returns 100 on a refused image read. src/stub/pool.puck:48–71 returns null both on exhaustion and OS commit failure, which map.puck:107–108 converts to 101. src/node/scheduler.puck:871–879 retries diagnostics for 20 and interprets 101 as room exhaustion.

**Consequence and choice.** A failed plan read and a failed image read can trigger different recovery paths for the same storage failure. A failed commit can look like an undersized pool. Define priority by operation and align the table with the observed distinctions, or preserve causes across layers and distinguish storage, commit and capacity. Recommend preserving causes while keeping BUD04 as the common budget category where applicable.

## P05 · Full retirement queue can lose a mapping · High · Confirmed failure path

**Contract and observation.** spec/abi.md §§5–6 and spec/image.md §7 require deferred reclamation after the worker epoch. src/stub/host.puck:262–299 retries insertion into 256 slots 100,000 times, reclaiming and sleeping after misses. It then returns without inserting the handle or reporting failure. A worker that stays active in an old epoch through every attempt can keep all slots occupied. The 257th retirement would never reach src/stub/map.puck:214–225 even after the worker exits. Reachability under normal scheduling is unmeasured.

**Consequence and choice.** The code extent, cells and retained file views can remain allocated for the process lifetime. Waiting without a limit preserves ownership but can stall the caller. Alternatively, retain the pending handle in a bounded owner and propagate backpressure before more plans are accepted. Recommend explicit backpressure and testing eventual release after a delayed worker.

## P06 · Unwind deregistration failure is ignored · High · Missing failure contract

**Contract and observation.** spec/image.md §§5,7 calls for rollback on failure and removal of registered unwind rows before returning pages. src/stub/win/os.puck:534–539 returns whether RtlDeleteFunctionTable succeeded. src/stub/map.puck:214–225 discards the result and calls Pool.give unconditionally, including during rollback at line 53. src/stub/pool.puck:78–87 decommits and marks the range free. Linux removal always succeeds in src/stub/linux/os.puck:515.

**Consequence and choice.** If removal fails with the registration still active, the OS could consult released or reused memory. No such OS failure was induced. Quarantine affected extents and report a failure, consuming capacity, or terminate the process on this condition, sacrificing availability. Recommend quarantine until successful removal, with a defined shutdown policy if cleanup cannot finish.

## P07 · Swapchain image capacity · Medium · Missing documentation

**Contract and observation.** spec/frame.md §1 requires Vulkan 1.3 and the stated device and surface capabilities. src/gpu/vulkan/swapchains.puck:14,161–203 limits a chain to eight images, caps the requested count at eight and treats any result other than success from getSwapchainImagesKHR as failure. card.puck:317–341,457–474 addresses slots with an index masked by 7. A surface returning more than eight images cannot complete this path.

**Consequence and choice.** A compatible device by the published list may still fail to produce a usable chain. Advertise and diagnose the extra limit, or allocate the image resources from the actual count, increasing memory requirements. Recommend a specific diagnostic and a documented limit unless broader support is required.

## P08 · Spill statistics are sampled incompletely · Medium · Confirmed discrepancy

**Contract and observation.** spec/frame.md §2 requires refusal on any of four nonzero statistics where statistics are available. src/gpu/vulkan/drawing.puck:248–265,407–426,452–458 inspects at most four executables and 48 statistics per executable and discards query results. A matching nonzero statistic in position 49 is invisible to the check.

**Consequence and choice.** A pipeline can pass despite a condition requiring FRM02. Read every available entry, with allocation and retry costs, or refuse when the result cannot be inspected completely, potentially rejecting working pipelines. Recommend complete enumeration and a distinct diagnostic for incomplete inspection.

## P09 · A near tie in unit64 interpolation can take the opposite arc · High · Confirmed discrepancy

**Contract and observation.** spec/frame.md §3 wraps differences modulo four turns and breaks a two-turn tie toward now. spec/arithmetic.md §2 defines steps of 2^−62. src/compiler/checker/sampling.puck:168–182,203–228,247–256 computes the wrapped integer difference but tests the tie after conversion to float32. With before = −1 and now = 1 + 2^−62, the wrapped difference is −2 + 2^−62. It rounds to −2. The negative starting value then selects +2. At between = 1/4, the displayed coordinate becomes −0.5 instead of approximately −1.5. The two paths differ by a full turn at that instant and by half a turn at 1/8.

**Consequence and choice.** Animation can run in the opposite direction at a boundary. Test the exact two-word difference before conversion, adding integer checks, or define rounding before the tie test and accept the enlarged tie interval. Recommend the exact test with adjacent representable inputs. Only presentation is affected.

## P10 · Relative coordinate saturation is partial · Low · Confirmed implementation difference

**Contract and observation.** spec/frame.md §3 requires saturation to fixed64 before converting each difference. spec/arithmetic.md §2 excludes −2^63 from fixed64. src/compiler/checker/sampling.puck:184–201 clamps only the high word on signed overflow and leaves the low word unchanged. Raw (2^63 − 1) minus (−1) produces 0x7FFFFFFF00000000 at conversion, rather than 0x7FFFFFFFFFFFFFFF. The exact reserved minimum does not trigger signed overflow either.

**Consequence and choice.** Intermediate bits differ. The current float32 conversion loses those low bits at that magnitude, so no visible difference was established. Require exact saturation of both words including the reserved endpoint, or explicitly permit results equivalent after conversion with an equivalence proof. Recommend exact saturation unless such a proof justifies the shortcut.

## P11 · A composed frame can exceed executor limits · Medium · Confirmed discrepancy

**Contract and observation.** spec/frame.md §4 limits a program to 1–16 passes and descriptor ranges to 128 MiB. src/compiler/checker/passes.puck:202–244 checks individual dimensions and 32-bit offsets, src/compiler/composer.puck:955–1016 concatenates passes across instances, and src/std/contracts/blueprints.puck:314–331 serializes the total. There is no corresponding aggregate check there. Seventeen one-pass instances produce 17 records. FramePrograms.check in src/std/contracts/frameprograms.puck:53–77 refuses them at prepare. The same reader accepts a zero-pass header, though the composer omits the program in this case. A 4,194,240-element kernel returning eight words per element needs 268,431,360 bytes for both Vulkan slices. src/gpu/vulkan/drawing.puck:179–181,529–536 refuses this allocation.

**Consequence and choice.** A plan can compose and then lose its picture on preparation. Enforce the limits when composing each target, or make them target-specific runtime capabilities and specify fallback. Recommend early target-specific checks and a matching zero-pass rule in the shared reader. See also budget §4 for GPU accounting.

## P12 · Refusing a program also releases the previous scene's input · Medium · Ambiguity

**Contract and observation.** spec/frame.md §§2,5 says to keep drawing the previous program from its own region while awaiting a replacement, and skip draws needing missing fields. On refusal, src/node/scenes.puck:107–111 clears the scene's region. src/node/frames.puck:235–252 still passes the previous program to the card. src/std/contracts/presentslots.puck:117–120 returns no snapshot for a null region. src/gpu/vulkan/drawing.puck:602–637 skips dependent draws and entire snapshot-dependent compute chains. A previous scene with only snapshot-dependent draws can thus show only its clear color.

**Consequence and choice.** A player can lose the previous picture even while the old program remains selected. Retain the old region until replacement with an explicit lifetime cost, preserve a final snapshot, or specify the current limited fallback. Recommend retaining a bounded final snapshot if visual continuity is required, otherwise explicitly distinguish pending from refused replacements.

## P13 · The first missing image does not incur the 16 ms delay · Low · Confirmed discrepancy

**Contract and observation.** spec/frame.md §6 requires 16 ms after an unsuccessful attempt without a clock. src/gpu/vulkan/card.puck:241–259 calls Pacer.no_image then waits only for tries > 1. src/gpu/vulkan/pacer.puck:94–109 increments tries and clears it after presentation. After a resize the first miss is retried immediately.

**Consequence and choice.** This changes responsiveness and retry pacing. Delay every miss for a simple rule, or allow one immediate retry to use a rebuilt swapchain. Recommend explicitly allowing that retry.

## P14 · Fixed frame runs do not collect the last two GPU samples · Medium · Confirmed discrepancy

**Contract and observation.** spec/frame.md §7 promises timings for a fixed frame run with timestamp support. src/gpu/vulkan/card.puck:285–286 collects queries on slot reuse. src/gpu/vulkan/passtimes.puck:85–112,120–131 emits no report without collected samples. src/node/frames.puck:241–256,268–279 returns early on the first frame and reports on completion before shutdown. card.puck:121–158 drains without reading final queries. A two-frame run on a healthy queue with two slots has no slot reuse and no pass timings. A three-frame run can report just one.

**Consequence and choice.** Small measurements can be absent and the final frames excluded. Collect pending queries after a successful drain and report the actual sample count, or explicitly define a delayed sample window that omits in-flight frames. Recommend final collection for fixed runs and a separate periodic sampling policy for interactive runs.

## P15 · The web version does not cover the whole deployment · Medium · Confirmed discrepancy

**Contract and observation.** spec/web.md §1 calls version the digest of everything served. src/puckc/webpages.puck:90–136 hashes only the concatenation of compiler, launcher, worlds and sources, before plays and play bundles are produced. src/stub/web/page.js:537–551,609–612 uses this value to invalidate compiler outputs and decide whether saved worlds need an author build. A change limited to card.js leaves version untouched.

**Consequence and choice.** A host cannot use version to identify all deployed files. Define a complete manifest digest with explicit boundaries and self-exclusion, or specify the four-part key as compiler cache identity. Recommend an explicit cache key plus independent deployment identity if needed.

## P16 · Wait results differ between the page, helpers and the OS wrapper · Medium · Confirmed discrepancy

**Contract and observation.** spec/web.md §§3,5 requires helper memory.atomic.wait32 and a page.wait result of 1 on mismatch. src/stub/web/system.js:295–320,465,581–584 ignores expected on the cooperative path and uses JavaScript Atomics.wait for helpers, folding a not-equal result into 0. src/stub/web/os.puck:537–540 prechecks expected but maps nonzero results of the import to timeout. src/stub/team.puck:394–426 rechecks the word. A change between the helper precheck and wait is reported as a wake.

**Consequence and choice.** A replacement host following the published code 1 gets a timeout at the wrapper. Preserve the three statuses end to end and specify the required atomic comparison independently of the instruction, or document weaker wake semantics and require callers to recheck. Recommend preserving statuses and keeping the caller recheck.

## P17 · Browser image capacity across generations · Medium · Missing documentation

**Contract and observation.** spec/web.md §4 describes imports by slot without giving a resident image limit. src/stub/web/launcher/map.puck:39,67–77,123–130 allocates one of 4,096 shared rows for each mapped entry and returns .full if none is free. Existing mappings use the same table. With 4,095 rows occupied, a new plan needing two rows can fail even if the page has enough memory for its code. The distinct requirement that imports be acyclic is already stated in spec/plan.md §§2 and 7. See src/node/plans.puck:523–545 and the web installation order at src/stub/web/launcher/map.puck:163–185.

**Consequence and choice.** A plan can fit in isolation but fail while a previous generation remains resident. Document the current host capacity and account for simultaneous generations during admission, or grow the table and update the shared interface at additional memory and synchronization cost. Recommend explicit admission accounting and a diagnostic that distinguishes exhausted rows from an invalid import graph.

## P18 · No WebGPU can mean headless success or NOD36 · Medium · Confirmed discrepancy

**Contract and observation.** spec/web.md §6 says a missing WebGPU stops the node with NOD36. src/stub/web/page.js:406–431,554–576 reports the problem, supplies begin = 2 or requests --headless. src/gpu/web/card.puck:86–103 treats 2 as successful blind mode and only fails on 0 or missing lookup. src/node/frames.puck:214–217 skips draws. A failed adapter request reaches this fallback.

**Consequence and choice.** A caller expecting a failed run can instead advance simulation without a picture. Require explicit headless selection or define automatic fallback and report it to the caller. Recommend requiring explicit opt-in for an interactive run and preserving 2 for deliberately headless callers.

## P19 · Nonstandard gamepads are interpreted as standard · Medium · Confirmed discrepancy

**Contract and observation.** spec/web.md §7 and spec/input.md §7 describe standard-mapped devices. src/stub/web/page.js:267–280 tests only connected, then reads fixed axis and button positions. src/os/web/webinput.puck:82–90,168–195 applies the standard map to browser indices 0–7. A device with an empty mapping string and a different button order can report its first button as south.

**Consequence and choice.** The wrong controls reach the player's tick, including in recorded inputs. Filter nonstandard devices with a clear message or support explicit per-device maps. Recommend filtering until a validated mapping is available, and describing the index limit.

## P20 · Input pixels and framebuffer pixels use different scales · Medium · Ambiguity

**Contract and observation.** spec/web.md §§6–7 calls input coordinates pixels of the picture. src/stub/web/page.js:104,203–211 uses client dimensions and client positions. src/stub/web/card.js:122–136 multiplies dimensions by devicePixelRatio before submitting to src/gpu/web/card.puck:233–240. At ratio 2, the center of an 800-pixel CSS canvas has x = 400 in input and x = 800 in the 1,600-pixel framebuffer.

**Consequence and choice.** Code that compares these raw quantities can misplace a cursor. Define separate CSS and framebuffer coordinates and give the conversion, or convert the input records themselves, changing recorded values. Recommend preserving distinct spaces and documenting the conversion and rounding.

## P21 · Network opt-in is lost on the author launch path · Medium · Confirmed discrepancy

**Contract and observation.** spec/web.md §10 describes ?network for the page. src/stub/web/page.js:426–428,570–576,609–615 passes --network to direct play only. A seed, source edit or saved older version triggers author(), which omits the flag. src/puckc/running.puck:734–735,1024 forwards network only when set.

**Consequence and choice.** The same world can stop exchanging datagrams when reopened with a seed or edited. Forward the explicit query on every equivalent launch, or define a separate author opt-in and explain it in the editor. Recommend forwarding the existing explicit opt-in consistently.

## P22 · Browser persistence does not enforce all published guarantees · High · Confirmed discrepancy and missing failure semantics

**Contract and observation.** spec/web.md §11 promises one saving page, excludes running and log.txt, and describes one transaction per turn with disk-like saves. src/stub/web/page.js:35–70 sets mine true if navigator.locks is absent and submits relaxed IndexedDB transactions without waiting for completion. Lines 406–419 exclude both transient files for direct play. The author callback at 575–579 uses two transactions and excludes only running from store changes. src/stub/web/system.js:57–77 batches notifications asynchronously. Two pages without Web Locks but with IndexedDB can both believe they own persistence.

**Consequence and choice.** Concurrent writers can overwrite each other's saves. A completed in-memory write does not establish durable browser storage, and compiler and store writes can complete independently. Require the lock or an alternate exclusive lease before enabling persistence and define the transaction and acknowledgement boundary, or make storage best-effort and disclose weaker guarantees. Recommend read-only fallback without ownership, one shared transient-file filter and an explicit per-save completion signal.

## P23 · A missing web snapshot can expose a previous kernel result · High · Confirmed cross-target discrepancy

**Contract and observation.** spec/frame.md §4 requires skipping a snapshot-dependent compute chain and its draws when no snapshot matches. spec/web.md §6 uses the same frame program. src/gpu/web/card.puck:211–245 filters each pass only by its own shown field. src/stub/web/card.js:164–197 submits the remaining commands against existing program buffers. A kernel reading shown(x) can be skipped while a draw reading only the kernel output still runs. src/compiler/checker/{snapshot_reads:420–444,checker:374–385,shading:86–108}.puck and src/compiler/composer.puck:993 permit this within one module. Reads count per pass. A computed-only consumer reads push.work without importing the producer's snapshot and gets shown=none. See cases/{sampled,computed}.puck for each side of this pattern. src/gpu/vulkan/drawing.puck:602–637 gates the whole chain.

**Consequence and choice.** A browser may display stale data where Vulkan skips the draw. Use the same conservative gate on both, or track transitive pass dependencies so only affected passes are skipped at additional metadata cost. Recommend the shared gate and a missing-snapshot producer/consumer case.

## P24 · Web helper cancellation cannot match the native timeout · Medium · Missing platform exception

**Contract and observation.** spec/abi.md §8 requires interrupting later speculative work after 50 µs and specifies native mechanisms. spec/web.md §3 reuses helpers without stating a cancellation alternative. src/stub/team.puck:303–344,353–382 attempts interruption, but src/stub/web/os.puck:449–450 implements stop as a no-op. A later range that enters a very long loop can continue after a preceding range exits.

**Consequence and choice.** Joining can delay the browser tick even when sequential evaluation skips the work. Add cooperative cancellation points or decline speculative execution on web where termination cannot be bounded. Recommend the latter until a portable cancellation mechanism exists. No browser stall was induced.

## P25 · Web host return type and overwrite boundaries · Low · Missing documentation

**Contract and observation.** spec/web.md §5 omits a return type for send_datagrams although src/stub/web/launcher/pictures.puck:24–25,50–51 and src/os/web/datagramsockets.puck:6–23 use u32. src/stub/web/page.js:343–360 returns 0 before the socket opens and 1 when the batch is handed off. The same section calls mode 3 overwrite but does not define truncation. src/stub/web/system.js:77–93,541–557 writes from position zero and retains the larger length. Replacing ABC with X leaves XBC, matching the non-truncating native opens in src/stub/{linux/os:169,win/os:288}.puck.

**Consequence and choice.** Independent hosts may use incompatible signatures or discard file tails. Specify the existing result and non-truncating behavior, or change all adapters and callers together to require full replacement and a defined delivery status. Recommend specifying the result as local acceptance only and making truncation a separate operation.

## P26 · Partial and empty player data · Low · Ambiguity

**Contract and observation.** spec/web.md §9 describes prompting when a world has no data. src/stub/web/page.js:461–468,486–508,597–605 asks automatically only if every remaining input lacks a digest. A previously supplied file can suppress the prompt for a second missing name. A zero-byte file gives an empty digest and no stored object.

**Consequence and choice.** A player may need the Data action to supply a missing input and cannot distinguish an empty file from absence. Prompt per missing required name and hash empty files, or define the present all-empty behavior and let worlds handle absence. Recommend defining empty versus absent consistently with the release data contract before changing prompts.

## P27 · Shader integer saturation stops short of the maximum · High · Confirmed discrepancy

**Contract and observation.** spec/pir.md §3 promises saturation to i32 or u32 for shade floor and shade nearest. spec/lang.md describes sat(floor(x)) and sat(round(x)). src/compiler/checker/shading.puck:219–232 accepts arbitrary float32. src/compiler/shaders.puck:205–214 clamps rounded floats to 0x4EFFFFFF or 0x4F7FFFFF before conversion. The shared shader graph also feeds WGSL (wgsl.puck:174–177,265). Those bit patterns represent 2³¹ − 128 and 2³² − 256. A finite signed input of exactly 2³¹ therefore converts to 2147483520, short of 2147483647. The same holds for unsigned 2³² and 4294967040.

**Consequence and choice.** Shaders relying on maximum-value sentinels or endpoint mapping can miss the endpoint. Select the integer maximum for finite overflow after a safe conversion, or standardize the smaller float-representable caps at the cost of different saturation rules. Recommend integer endpoint selection and tests just below, at and above the limits on both targets. Check NaN separately because the general floating-point contract leaves NaN results unspecified.

## P28 · The verifier accepts counter writes the back ends cannot honor · High · Confirmed discrepancy at the PIR boundary

**Contract and observation.** spec/pir.md §3.6 specifies stamp u64 with a constant selector. src/compiler/steps.puck:78,231–234 gives stamp the atomic Wprr0 form. src/compiler/pir.puck:245–250 and verifier.puck:86,280–297,582–590,655–697 allow u32 and a parameter operand. src/compiler/selection.puck:3866–3876 uses u64 and substitutes counter zero when the operand is not an immediate. forms.puck:736–738 and wasm_code.puck:748–754 write eight bytes. A node function using stamp u32 at the last four bytes of its buffer can write four bytes past it. Generated probes at probes.puck:232–292,298–354 use constant u64 selectors as specified.

**Consequence and choice.** Unchecked hand-written PIR can corrupt adjacent memory or silently measure a different counter. Restrict verification to constant u64 selectors and u64 results or implement widths and dynamic selection in all targets with a hardware support policy. Recommend the verifier restriction plus negative parser-to-back-end cases. No ordinary source-language caller was found.

## P29 · An internally inconsistent proof passes static checks · Medium · Ambiguity in verifier scope

**Contract and observation.** spec/pir.md §3.3 rejects contradictions with known bounds but does not say whether the proof itself must describe a nonempty set after applying nonzero. src/compiler/pir_text.puck:700–703 accepts both fields. verifier.puck:773–813 checks order, intersection and whether the operand was already known to be zero. For an unknown u32 parameter, prove %x, 0, 0, nonzero passes and known() certifies the result as a nonzero divisor (817–828). No value can satisfy this. evaluator.puck:146–151 refuses the claim for every concrete value. edited.puck:583–599 can replace a contradicted claim with 1, outside the interval.

**Consequence and choice.** A malformed producer can supply inconsistent optimizer facts. Reject empty intersections including the nonzero flag, or explicitly permit unreachable contradictions and require elimination before use. Recommend rejection for a self-contradiction even when the operand is unknown. Keep separate the existing treatment of valid proofs made unreachable by specialization.

## P30 · Numbered built-ins can turn into ordinary shader locations · Medium · Confirmed discrepancy at the PIR boundary

**Contract and observation.** spec/pir.md §5 requires a unique vertex position result. src/compiler/pir_text.puck:429–435 permits numbers on any binding. verifier.puck:1504–1548 compares complete binding records, checks position by name and checks built-ins by name and type without requiring an absent number. A lone float32x4 @position(0) can satisfy the position test. src/compiler/shaders.puck:631–648 treats every numbered binding as a location, so this becomes location 0 and leaves the vertex stage without a position. Likewise @position and @position(1) look distinct.

**Consequence and choice.** Invalid stage interfaces can escape PIR validation and fail later. Reject numbered built-ins during parsing or verification, or normalize the spelling before uniqueness checks and emission. Recommend rejection in the verifier so constructed modules and parsed text get the same protection. No front-end exposure was established.

## P31 · Version 6 Boot fields occupy different offsets · High · Confirmed discrepancy

**Contract and observation.** spec/abi.md §1 Boot puts flags at 92, ticks at 96, frames at 104, supplied data count at 112 and reserved zero at 116. In src/std/contracts/boots.puck:20–37 they occur at 100, 104, 112, 92 and 96 respectively under spec/layout.md §2. Both layouts are 120 bytes. src/stub/stub.puck:425–440 and src/node/scheduler.puck:274–277,1533,4614 use the same implementation type. boots.puck:81–107,111–176 tests structure via that type. A conforming writer setting record bit 0 and no data supplies a count of one to the implemented decoder. Its length check rejects this with ABI06. A tick limit at 96 can instead occupy the reserved and flags words.

**Consequence and choice.** Independent readers can reject valid launches or act on the wrong flags and limits. Keep the published order and move the struct fields, or publish the implemented order and revise independent readers. Recommend the published order, with byte-offset assertions for every field, explicit reserved-zero handling and an independent launch fixture. Decide versioning for any retained external records. Keep both sides synchronized.

## P32 · Native wait and wake have different edge semantics · Medium · Confirmed discrepancy and missing documentation

**Contract and observation.** spec/abi.md §5 limits wake to the requested count and associates wait results 0, 1 and 2 with wake, mismatch and timeout. src/stub/host.puck:439–449 forwards the arguments. src/stub/win/os.puck:866–874,1437–1443 broadcasts for zero or more than 64, rounds finite waits up to milliseconds and maps non-timeout API failures to wake. src/stub/linux/os.puck:750–757,935 passes a bounded count to futex, caps finite seconds and treats interruption as wake. Both treat u64.MAX as infinite. Windows wake(word, 0) can therefore wake all waiters. The scheduler generally requests one and rechecks after a wait (scheduler.puck:2218,4063–4077). See P16 for the separate web status loss.

**Consequence and choice.** Callers cannot infer that a word changed from status 0, or expect identical timeout granularity. Define zero as a no-op with an explicit broadcast sentinel and require rechecking, or adopt the Windows special counts everywhere. Recommend the former and document interruption, rounding and the infinite timeout. Test the same status and count matrix on each host.

## P33 · Claim order versus entry order in each · Medium · Ambiguity

**Contract and observation.** spec/abi.md §5 says calls begin in index order. src/stub/team.puck:240–280,292–299 allocates indices with atomic addition, then invokes the target separately. Index 0 can be claimed before index 1 but enter the target after it. src/node/scheduler.puck:3109–3110 performs separate joined batches for sealing and ticking.

**Consequence and choice.** A caller relying on ordered visible actions inside the targets could observe a different order. Guarantee ordered assignment only and require independent targets, or serialize an explicit initialization step before parallel work at extra cost. Recommend ordered assignment and a stated join boundary, preserving the stronger wording until agreed.

## P34 · Callback registration while changing generations · High · Suspected issue requiring investigation

**Contract and observation.** spec/abi.md §6 requires pinning before checking a target and draining callbacks at takeover. src/stub/gates.puck:26–38,44–71 reads the target separately from the closing and open flags. src/stub/host.puck:420–434 drains existing pins, resets gates and resumes workers. src/stub/stub.puck:511–522 then releases the old mapping. It is unclear whether callbacks arriving during the closed interval must have finished reading gate state before a subsequent registration reopens the same index. The current scheduler rejects takeover at scheduler.puck:3883. src/os/win/win.puck:270–290 registers and closes gate 0.

**Consequence and choice.** A future node taking over needs a defined guarantee that a callback uses the matching generation throughout. Require callback sources to stop until reset and registration complete, or synchronize acquisition of a single generation and gate record. Recommend defining and checking the latter before supporting takeover. This is an interleaving question, with no observed failure in the current scheduler.

## P35 · Identity of a retired mapping during concurrent reclamation · High · Suspected issue requiring investigation

**Contract and observation.** spec/abi.md §6 and spec/image.md §7 require a worker to observe the relevant retirement epoch. src/stub/host.puck:262–307 checks an epoch before claiming the slot by handle alone. Calls to reclaim can overlap through wait, quiescent and unmap (host.puck:439–456 and src/node/scheduler.puck:699,887,4063,4575,4716). src/stub/map.puck:40–54,214–225 allocates and releases mapping addresses. A reused handle in a recycled slot has a different epoch. The source does not establish that a check and a later claim always refer to the same retirement when an address is reused.

**Consequence and choice.** The worker-lifetime guarantee depends on identity across the whole operation. Serialize reclamation, or claim the slot before testing its epoch and release the claim if readers remain. Recommend first checking this invariant under controlled scheduling and address reuse, then retaining a single validated identity throughout reclamation. No address reuse or premature release was demonstrated. P05 concerns queue capacity independently.

## P36 · Which boundary forbids optional float results · Medium · Ambiguity

**Contract and observation.** spec/abi.md §1 forbids float32? across modules. spec/lang.md allows optional floating-point returns. src/std/text/{decimals:812,json:2041}.puck exports and calls one across source modules. src/compiler/checker/faces.puck:338–349,391–426 accepts the payload type and writes i32 as placeholder signature text. src/compiler/interfaces.puck:526–530 represents an optional by payload and flag. linker.puck:190–212 derives the machine signature from lowered values. A call between source modules linked into the same image need not cross an image boundary.

**Consequence and choice.** Authors and external toolmakers cannot infer where enforcement occurs or which text is canonical for this case. Specify the restriction at the image boundary and reject such imports and exports there, or define a portable float-plus-flag signature and remove the special case. Recommend checking a separately linked producer and consumer before deciding, and explicitly distinguishing source modules from linked images.

## P37 · Exact MXCSR at every call and return · Medium · Suspected issue requiring investigation

**Contract and observation.** spec/abi.md §§1–2 gives an exact register value of 0x1F80 at every boundary. src/compiler/thunks.puck:92–116,121–162,169–189 sets that value on foreign inbound entry and restores the caller's register afterwards. No matching reset was apparent for ordinary returns, outgoing foreign calls or process start. Floating-point status flags can change independently of the rounding and exception controls. A calculation that rounds an inexact value is a relevant test.

**Consequence and choice.** A literal whole-register comparison may disagree with the intended arithmetic environment even when control bits are correct. Require full normalization on every boundary at a cost, or define exact control bits and specify the status flags separately. Recommend the latter after checking the generated code and intended callers. Register state was not sampled.

## P38 · Long diagnostic lines and last-line ownership · Medium · Missing documentation and ambiguity

**Contract and observation.** spec/abi.md §5 says log appends one atomic UTF-8 line with LF. src/stub/host.puck:157–176 caches up to 1024 bytes outside the output mutex. src/stub/terminal.puck:200–228,262–296 serializes stdout within the process but truncates the file payload at 3500 bytes and adds a suffix. A UTF-8 character crossing that byte boundary can be split. For inputs of at least 4096 bytes stdout and the added newline use separate writes. src/stub/stub.puck:531–536 uses the cached text for exit diagnostics.

**Consequence and choice.** The terminal, file and exit message may differ. Define a common bounded UTF-8 line with explicit truncation, or promise complete output at a specific sink and label the other sinks as summaries. Recommend naming each sink and its limit, preserving UTF-8 boundaries and updating the cached line under the same lock as the write.

## P39 · Gate failure diagnostics have no distinct return channel · Low · Ambiguity

**Contract and observation.** spec/abi.md §5 assigns ABI05 to invalid index and ABI04 to invalid class, and says registration failure returns null. src/stub/gates.puck:41–53 returns false for both. src/stub/host.puck:458–461 returns null without logging a code. Index 64 and class 7 are indistinguishable to the caller.

**Consequence and choice.** The references may be design labels or promised observable diagnostics. Define them as classifications with null as the sole result, or expose the specific cause through diagnostics. Recommend preserving null and specifying where each code is reported if it is meant to be observable.
