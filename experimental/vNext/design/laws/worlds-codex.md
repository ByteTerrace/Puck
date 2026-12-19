| sound | vacuous | circular | weak | misleading | fragile | double | total |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 280 | 5 | 5 | 34 | 20 | 5 | 1 | 350 |

# Worlds law review

The Release runner’s `--list` at f5698697ef84 gave 1,176 laws, one more than the brief. I read all 350 under the sixteen worlds prefixes. Unlisted laws are sound for their stated check by inspection. The demonstrations show misses by the named laws. Other laws may catch it. References start in `bootstrap/Laws`.

Windows Release at b85da5b1b1, selected by exact name with `--fast`, gave 230 passes, 0 failures, 2 not run (channel/linux-directory-sync, m2/agree) and 118 slow skips.

## Demonstrated on Windows · 53 laws

| Law | File and line | Verdict | What got through and what to check |
|---|---|---|---|
| `m2/agree` | M2Evidence.cs:180 | misleading | Fixture A credited two machines for two empty files from one. Line 209 trusts filename prefixes. Count distinct recorded hosts, require all four machines for M2 and validate run, tick coverage and contents. |
| `m2/replay`<br>`node/serve-switch`<br>`node/shared-struct-switch` | M2Replay.cs:64<br>NodeLaws.cs:187,238 | circular | W01 copied half of each migrated vector, W25 none. The model (NodeLaws.cs:113) runs the compiler’s own migration. State matched at M2 tick 5,000. At 5,100 its hash began 040af049 clean, 75705309 under W01 and 17d77ad8 under W25. W37 also lost every widened struct member in shared-struct-switch. Derive expected fields independently across the edit, including both axes and signed extensions. |
| `stub/fault-full-disk` | StubFaultLaws.cs:426 | vacuous | W17 disabled every simulated disk-full failure. Either release running suffices. Require the failed growing write and check which record survived. |
| `stub/world-hundred` | StubFaultLaws.cs:321 | misleading | W17 disabled disk-full faults yet printed “full 13”. Count witnessed failures separately from draws, including Windows-only holds. |
| `stub/fault-update`<br>`stub/fault-install` | StubFaultLaws.cs:291,454 | weak | W18 passed trying one step per series (clean maxima 72, 48, 11). W30 passed with both half-write counts zero (clean 50, 46). Record the clean steps and require every reachable fault. |
| `stub/install-held-win` | WinQuitLaws.cs:196 | misleading | W22 replaced retry delay with indefinite wait. The reader shares deletion. Require REL23 and unchanged active stub while blocked, then promotion on release. Compare stub/promote-held. |
| `serve/shares` | ServeLaws.cs:71 | vacuous | W08 threw on every read. All IOExceptions vanish. W09 denied delete sharing. Hold a successful read across a witnessed write and replace. |
| `stub/silent-channel` | StubNetworkLaws.cs:47 | vacuous | Both unmodified object cases ended immediately (PKM20, 0.0 s). Oversize bodies fail before waiting (http.puck:233). W31 never connected and all three passed. Use valid lengths and confirm each partial transfer stalled. |
| `stub/quit-in-receive` | StubQuitLaws.cs:405 | misleading | W43 closed immediately after sending. The law still said the quit came during receive (exit 0 after 137 ms). Require a pending read at quit. |
| `stub/lying-length` | StubNetworkLaws.cs:93 | misleading | W44 left the certificate cached. The “certificate” case still passed without establishing a certificate request. Match the requested digest and measure stub reads separately from completed server writes. |
| `node/recordings` | NodeLibraryLaws.cs:272 | vacuous | W33 removed all recording vectors from discovery. Require named accept and refusal cases before iterating. |
| `stub/pkm-check` | StubLaws.cs:1829 | vacuous | Fixture B had zero images. Require the image manifest and both acceptance and refusal calls. |
| `release/install-server`<br>`release/install-tried`<br>`release/install-checkpoints`<br>`release/install-aside` | ReleaseVectors.cs:151,152,156,157 | weak | W07 discarded all three optional fields on read. Lines 94–98 inspect only launch and world prefixes. Compare decoded server, tried release, newer, older and aside against literals. |
| `stub/release-root` | StubLaws.cs:172 | weak | Fixture C passed with the test root reformatted. Compare the compiled public bytes and exercise both present and absent files. |
| `node/resume`<br>`node/resume-refusals`<br>`node/resume-installed` | NodeResumeLaws.cs:61,107,160 | weak | W03 forced restored epoch to zero. Two cases start at zero. Only fallback supplies epoch 1, judged through logs. PKM20 skips fallback here. Resume from distinct snapshots at nonzero epochs and decode the next checkpoint. |
| `node/records` | NodeRecordLaws.cs:11 | circular | W02 swapped device axes. The law replays the same mistaken sealed inputs. Predict commands directly from injected events. |
| `node/records-bounds` | NodeRecordLaws.cs:41 | misleading | W04 truncated the stored recording. The fixture jumps over unwritten bytes and reads only the log. Fill a small real buffer and decode its last complete tick. |
| `stub/quit-installed` | StubQuitLaws.cs:203 | circular | W40 resumed one tick early. It compares acceptance with its own resume log. Compare against decoded checkpoint bytes. |
| `stub/quit-switch` | StubQuitLaws.cs:134 | fragile | W29 delayed quit at 24 by 100 ms. Only 1 and 24 were requested before the end (158). Start each cut independently and require the actual boundary ticks. |
| `stub/play-trace` | StubLaws.cs:1654 | weak | W24 stopped after replay without going dormant. Played (1696) accepts EOF or silence after ticks. Require the dormant line and a live process. |
| `node/stub-program` | NodeLaws.cs:585 | weak | W28 slept forever after tick one. Low CPU passed. Require advancing checkpoints across the measured interval. |
| `stub/pools-bounded` | StubLaws.cs:856 | weak | W34 doubled code capacity. Refusal 101 anywhere after 1–399 maps suffices. Require exactly the mapping count that fits. |
| `serve/bad-first-save`<br>`serve/truncate-then-write` | ServeLaws.cs:9,102 | weak | W10 never published products. Success logs sufficed. Read and run the plan announced after recovery. |
| `m2/held-then-recorded` | M2Evidence.cs:150 | weak | W06 wrote empty evidence. Two filenames suffice. Compare both files with the specific ticks and metadata expected. |
| `m2/one-compiler` | M2Evidence.cs:121 | weak | W19 always wrote “unknown (no git)”. Commit fields with spaces escape comparison. Require real provenance in the clean checkout before comparing compilers. |
| `stub/committed` | StubLaws.cs:1452 | misleading | W32 lost memory readings after eight samples (clean 58). The “last” quarter ended there and “first” starts an eighth in. Linux counts private resident pages. Label each measure and require samples through completion. |
| `stub/ready-time` | StubRecordLaws.cs:148 | misleading | W14 froze the clock. Both ready times were 0.0 µs, every wait statistic 0.000 ms. Cross-check elapsed time independently and require plausible waits. |
| `stub/retired-count` | StubLaws.cs:713 | fragile | W38 ran no concurrent reclamation or observations. Accepted 0 calls, range 4294967295 to 0. Synchronize startup, require overlap and count search visits directly. |
| `node/snapshot` | NodeLaws.cs:668 | fragile | W39 forced the permanent pin attempt to return null. Its result is ignored and 200 samples depend on scheduling. Confirm pin acquisition and coordinate reads at each switch. |
| `serve/edits` | ServeLaws.cs:131 | misleading | W11 printed zero for every duration. Check stage totals and bound save-to-publication against external observations. |
| `stub/selector-long-server` | StubReadLaws.cs:116 | weak | W21 omitted the server argument to the trial. Have the trial echo all 1,023 bytes. |
| `node/ready` | NodeAdmissionLaws.cs:160 | weak | W26 exposed the event ring and started threads before initializing it. Check capacity at first access instead of after shutdown. |
| `stub/fetch-answers` | StubDamageLaws.cs:96 | weak | W27 returned 12 for busy. Masking with 7 made it 4. Linux opens neither holder. Compare full codes and report the two Windows cases separately. |
| `stub/release-texts` | StubLaws.cs:914 | weak | W15 printed refusal but exited successfully. Require the failure exit too. |
| `stub/park` | StubLaws.cs:486 | weak | W16 zeroed worker arguments. Assert each worker’s argument before and after parking. |
| `node/acknowledgement-write` | NodeAdmissionLaws.cs:294 | weak | W12 blamed the network. Assert NOD14 and the exact refusal report. |
| `node/refusals`<br>`node/worlds` | NodeLaws.cs:272,385 | weak | W23 blamed a missing device for a missing product. Worlds copies the reason from the report. W05 also reported slot + 1 in refusals. Derive reason and slot from the fixture. |
| `node/devices` | NodeLaws.cs:480 | weak | W13 doubled the tick period. Verify 60 ticks per simulated second against injected event times. |
| `channel/head-long-poll` | ChannelLaws.cs:84 | weak | W20 removed the wait cap. The 600-second request gets an immediate publication. Check the clamped deadline before publishing the changed head. |
| `node/plans-damaged` | NodeLibraryLaws.cs:86 | misleading | W35 changed PLN04 to PLN03. 10,001 of 12,000 matching codes suffice and UTF-8 refusals quietly skip comparison. Count exceptions separately and pin every common refusal. |
| `stub/poll-patience` | StubRecoveryLaws.cs:363 | weak | W36 allowed only 2.5 extra seconds of 25. The reply after 11 s fits a 10 s base plus 2.5 s. Check deadlines on a controlled clock near both edges. |
| `node/layouts` | NodeLibraryLaws.cs:129 | weak | W41 removed every layout vector. Handmade examples remain. Require the refusal inventory too. |
| `stub/store-path-bounds` | StubReadLaws.cs:39 | weak | W42 always refused 512 bytes (exit 1, clean 0). Windows excuses any share failure prefix. Probe filesystem support independently. |

## By reading only · 17 laws

| Law | File and line | Verdict | What got through and what to check |
|---|---|---|---|
| `stub/promote-held`<br>`stub/checkpoint-held`<br>`stub/selector-held`<br>`stub/record-held` | StubRecordLaws.cs:37,197,230,337 | misleading | Linux tests successful replacement. Broken REL23 handling escapes there, including blocked rollback at two attempts. Line 363 also waives proof the writer reached rename. Split and report blocked cases and witness the attempted rename. |
| `stub/trial-lost-saves` | StubResumeLaws.cs:100 | misleading | Line 136 silently drops the held checkpoint on Linux. Give premature promotion under a reader its own Windows law. |
| `stub/resume-hundred` | StubResumeLaws.cs:23 | misleading | Counts “killed as it quits” even if a normal exit beats the kill. Linux drops the hold draw. Require witnessed kills and list unavailable draws. |
| `release/tool` | ReleaseToolLaws.cs:29 | misleading | Line 99 silently omits the Windows version API elsewhere. Give a wrong displayed version a separate Windows check. |
| `stub/unmap-unwind` | StubLaws.cs:584 | misleading | On Linux a no-op removal passes with zero rows before and after. Name that result separately from Windows deregistration. |
| `stub/quit-in-connect`<br>`stub/quit-in-send` | StubQuitLaws.cs:495,525 | weak | A two-second timeout can mimic cancellation. Linux ignores kill’s exit (479–481). Check delivery and compare with an unsignalled control. |
| `stub/suspended-download` | StubNetworkLaws.cs:166 | weak | Linux ignores both signal results (158). With suspension lost, a loose timeout can pass. Confirm the stopped state and successful resumption. |
| `stub/real-disk` | StubDiskLaws.cs:17 | misleading | “Fits from” skips two page counts per step (196). A smaller threshold passes. Bisect to adjacent sizes and require actual out-of-space failures. |
| `stub/launch-times` | StubLaunchTimes.cs:12 | misleading | Any first request counts as head and duplicate marks overwrite timestamps. Only unchanged launch to node has a limit. Check request path, first marks and order. |
| `stub/plan-bounds` | StubBoundsLaws.cs:13 | weak | A silent read past input returning exit 1 passes. Check accesses against the actual length. |
| `stub/update` | StubLaws.cs:975 | fragile | Server time is fixed, stub.puck:860 reads real seconds. Correct updates fail after the shared fixture expires (ReleaseVectors:16). Control both clocks. |
| `node/real-time` | NodeLaws.cs:561 | fragile | Descheduling between tick and elapsed reads distorts a two-second rate. Bracket samples, repeat and report uncertainty. |
| `chain/mismatched-tick` | BoundaryLaws.cs:139 | double | Same 1 versus 2 as chain/refuse-gap (InputVectors:151). Input.cs:246 rejects before payload matters. Reverse the mismatch to catch a one-sided comparison. |

## Repeating the checks

Copy [worlds-codex.txt](worlds-codex.txt) to `bootstrap/Laws/planted/` in a scratch checkout. Build Release and run Puck.Laws `--plant --jobs 1 worlds-codex`. The fallback may credit a different law. Its list omits m2, lease, recording, prepare, report and state prefixes (Planting.cs:54).

My stock run (W01–06) stopped before planting on a clean failure in `x86/last-word-over-the-edge`. I reproduced the eight-byte frame for 2,048 one-MiB buffers at 557439ee74. The same confined law passed at 5a2a595a2c after merging the compiler team's fix 63759ccc7b. The worlds experiments below predate that merge.

All 44 changes passed the targeted laws. I used a temporary caller of Planting’s Read, Tree.Ready, Plant and TakeOut. Each batch first passed clean. For each change I ran just the listed names via Confined.Run with PUCK_LAWS_PLANTED=1 and repeated `--law NAME --require NAME`, requiring exit zero and the full count. W01–06 ran at 4c6d034301, W07–16/19–21/23 at 5b86e0f9b5, W17–18/25–27/30–33 at 377111c01e, W01 again and W22/24/28–29/34–36 at f1e632231b, W37–42 at 0aece89ae4 and W43–44 at 242c7f0ebb. Only review files differ. Runner.cs:204 sets allocation deltas to zero during planting. W32 reads a separate process. W01 also passed node/memory’s explicit allocation checks and node/snapshot. W24 also passed m2/replay.

A, B and C used separate inputs with unchanged binaries at 0aece89ae4. For A, set PUCK_M2_DIR to scratch evidence/m2 and take one current m2/replay output, duplicate its .about under a and b filename prefixes, keep machine and lines (100), empty both .lines and update their digests. B leaves spec/vectors/image empty. C copies src/stub/test-root/root.puck into src/stub/root.puck with two spaces after commas.

## What a green total leaves open

On 2026-12-19 the lead reported that neither Windows nor Linux ran m2/agree, stub/defender or (outside worlds) pe/defender. Here the first had no evidence directory and the second could not confirm scan coverage (PeLaws.cs:483–486). The latter honestly abstained. A missing selector can also be called Defender quarantine merely on Windows error 2 (StubLaws.cs:1106). Require a confirmed cause.

Fixture A printed “2 agree, from 2 machine(s)”. Changing b to one byte and updating its digest failed at line one. With `--first-failure --law m2/agree --law stub/pkm-check` on that mismatch I got “1 of 2 laws hold” without a single pass. Runner.cs:156,242 counts untouched laws by subtraction. Count completed passes. With no other failures, “not run” returns success unless required. A slow skip is separate.

I found no assertion gated by a CPU feature in this area. The real-disk parent checks ChildRun.Held(1). channel/linux-directory-sync reports missing strace, checks four file sequences and child exit, but never checks its law total (StoreLaws.cs:57–72). Require exactly one.

## Missing coverage

Require the same 10,000 inputs on all four charter machines through layout changes. Test an actual authority transfer across live peers, including duplicate and reordered events, nonzero epochs and competing updates during restart. The node currently refuses ports and takeover and produces unsigned prepare and report bodies (src/node/README.md:136–139). Check persistent storage recovery after power loss between write and directory sync.
