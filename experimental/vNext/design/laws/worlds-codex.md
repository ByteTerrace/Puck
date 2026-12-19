| sound | vacuous | circular | weak | misleading | fragile | double | total |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 284 | 5 | 5 | 31 | 19 | 5 | 1 | 350 |

# Worlds law review

Release `--list` at f5698697ef84 gave 1,176 laws, one more than the brief. I read all 350 under the sixteen worlds prefixes. Unlisted laws are sound for their stated check by inspection. A pass here means the named law missed the change. Other laws may catch it. References start in `bootstrap/Laws`.


## Demonstrated on Windows · 51 laws

| Law | File and line | Verdict | What got through and what to check |
|---|---|---|---|
| `m2/agree` | M2Evidence.cs:180 | misleading | Fixture A credited two machines for two empty files from one. Count distinct recorded hosts, require all four for M2 and validate run, tick coverage and contents. |
| `m2/replay`<br>`node/serve-switch`<br>`node/shared-struct-switch` | M2Replay.cs:64<br>NodeLaws.cs:187,238 | circular | W01, W25 dropped half or all migrated vectors. Model (NodeLaws:113) runs the compiler’s own migration. At 5000 state matched, at 5100 it began 040af049 clean, 75705309 under W01 and 17d77ad8 under W25. W37 also omitted all widened members. Derive expected fields independently across the edit, including both axes and signed extensions. |
| `stub/fault-full-disk` | StubFaultLaws.cs:426 | vacuous | W17 disabled every simulated disk-full failure. Either release running suffices. Require the failed growing write and check which record survived. |
| `stub/world-hundred` | StubFaultLaws.cs:321 | misleading | W17 still printed “full 13”. Count witnessed failures separately from draws, including Windows-only holds. |
| `stub/fault-update`<br>`stub/fault-install` | StubFaultLaws.cs:291,454 | weak | W18 passed trying one step per series (clean maxima 72, 48, 11). W30 passed with both half-write counts zero (clean 50, 46). Record the clean steps and require every reachable fault. |
| `stub/install-held-win` | WinQuitLaws.cs:196 | misleading | W22 replaced retry delay with indefinite wait. The reader shares deletion. Require REL23 and unchanged active stub while blocked, then promotion on release. Compare stub/promote-held. |
| `serve/shares` | ServeLaws.cs:71 | vacuous | W08 threw on every read. All IOExceptions vanish. W09 denied delete sharing. Hold a successful read across a witnessed write and replace. |
| `stub/silent-channel` | StubNetworkLaws.cs:47 | vacuous | Even clean, both object stalls ended immediately (PKM20, 0.0 s). Oversize bodies fail before waiting (http.puck:233). W31 never connected and all three passed. Require server witnesses and in-budget lengths. |
| `node/recordings` | NodeLibraryLaws.cs:272 | vacuous | W33 removed all recording vectors from discovery. Require named accept and refusal cases before iterating. |
| `stub/pkm-check` | StubLaws.cs:1829 | vacuous | Fixture B had zero images. Require the image manifest and both acceptance and refusal calls. |
| `release/install-server`<br>`release/install-tried`<br>`release/install-checkpoints`<br>`release/install-aside` | ReleaseVectors.cs:151,152,156,157 | weak | W07 discarded all three optional fields on read. Lines 94–98 inspect only launch and world prefixes. Compare decoded server, trial, newer, older and aside against literals. |
| `stub/release-root` | StubLaws.cs:172 | weak | Fixture C passed with the test root reformatted. Compare the compiled public bytes and exercise both present and absent files. |
| `node/resume`<br>`node/resume-refusals`<br>`node/resume-installed` | NodeResumeLaws.cs:61,107,160 | weak | W03 forced restored epoch to zero. Only fallback supplies epoch 1, judged through log lines. PKM20 skips fallback here. Resume from distinct snapshots at nonzero epochs and decode the next checkpoint. |
| `node/records` | NodeRecordLaws.cs:11 | circular | W02 swapped device axes. The law replays the same mistaken sealed inputs. Predict commands directly from injected events. |
| `node/records-bounds` | NodeRecordLaws.cs:41 | misleading | W04 truncated the stored recording. The fixture jumps over unwritten bytes and reads only the log. Fill a small real buffer and decode its last complete tick. |
| `stub/quit-installed` | StubQuitLaws.cs:203 | circular | W40 resumed one tick early. Both log lines agreed. Compare against decoded checkpoint bytes. |
| `stub/quit-switch` | StubQuitLaws.cs:134 | fragile | W29 delayed quit at 24 by 100 ms. Only 1 and 24 were requested before the end (158). Start each cut independently and require the actual boundary ticks. |
| `stub/play-trace` | StubLaws.cs:1654 | weak | W24 stopped after replay without going dormant. Played (1695) accepts EOF or silence after ticks. Require the dormant line and a live process. |
| `node/stub-program` | NodeLaws.cs:585 | weak | W28 slept forever after tick one. Low CPU passed. Require advancing checkpoints across the measured interval. |
| `stub/pools-bounded` | StubLaws.cs:856 | weak | W34 doubled code capacity. Any refusal between 1 and 399 mappings suffices. Require exactly the mapping count that fits. |
| `serve/bad-first-save`<br>`serve/truncate-then-write` | ServeLaws.cs:9,102 | weak | W10 never published anything. Read and run the plan announced after recovery. |
| `m2/held-then-recorded` | M2Evidence.cs:150 | weak | W06 wrote empty evidence. Two filenames suffice. Compare both files with the specific ticks and metadata expected. |
| `m2/one-compiler` | M2Evidence.cs:121 | weak | W19 always wrote “unknown (no git)”. Spaces exempt every such commit. Require real provenance in the clean checkout before comparing compilers. |
| `stub/committed` | StubLaws.cs:1452 | misleading | W32 lost memory readings after eight samples. The “last” quarter ended there and “first” starts an eighth in. Linux counts private resident pages. Label each measure and require samples through completion. |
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
| `node/refusals`<br>`node/worlds` | NodeLaws.cs:272,385 | weak | W23 blamed a missing device for a missing product. W05 also moved the live slot by one in refusals. Derive reason and slot from the fixture. |
| `node/devices` | NodeLaws.cs:480 | weak | W13 doubled the tick period. Verify 60 ticks per simulated second against injected event times. |
| `channel/head-long-poll` | ChannelLaws.cs:84 | weak | W20 removed the wait cap. Check the clamped deadline before publishing the changed head. |
| `node/plans-damaged` | NodeLibraryLaws.cs:86 | misleading | W35 changed PLN04 to PLN03. Only 10,001 matching codes suffice and UTF-8 refusals quietly skip comparison. Count exceptions separately and pin every common refusal. |
| `stub/poll-patience` | StubRecoveryLaws.cs:363 | weak | W36 allowed only 2.5 extra seconds of 25. The server delays 11 s against 10 s base. Check deadlines on a controlled clock near both edges. |
| `node/layouts` | NodeLibraryLaws.cs:129 | weak | W41 removed every layout vector. Handmade examples remain. Require the refusal inventory too. |
| `stub/store-path-bounds` | StubReadLaws.cs:39 | weak | W42 always refused 512 bytes. Windows excuses any share failure prefix. Probe filesystem support independently. |

## By reading only · 15 laws

| Law | File and line | Verdict | What got through and what to check |
|---|---|---|---|
| `stub/promote-held`<br>`stub/checkpoint-held`<br>`stub/selector-held`<br>`stub/record-held` | StubRecordLaws.cs:37,197,230,337 | misleading | Linux tests successful replacement. Broken REL23 handling escapes there, including blocked rollback at two attempts. Line 363 also waives proof the writer reached rename. Split and report blocked cases and witness the attempted rename. |
| `stub/trial-lost-saves` | StubResumeLaws.cs:100 | misleading | Line 136 silently drops the held checkpoint on Linux. Give premature promotion under a reader its own Windows law. |
| `stub/resume-hundred` | StubResumeLaws.cs:23 | misleading | Counts “killed as it quits” even if a normal exit beats the kill. Linux drops the hold draw. Require witnessed kills and list unavailable draws. |
| `release/tool` | ReleaseToolLaws.cs:29 | misleading | Line 99 silently omits the Windows version API elsewhere. Give a wrong displayed version a separate Windows check. |
| `stub/unmap-unwind` | StubLaws.cs:584 | misleading | On Linux a no-op removal passes with zero rows before and after. Name that result separately from Windows deregistration. |
| `stub/lying-length` | StubNetworkLaws.cs:93 | misleading | Counts completed server writes. A partial final write can feed more bytes than the printed maximum. Count actual stub reads and bytes stored. |
| `stub/real-disk` | StubDiskLaws.cs:17 | misleading | “Fits from” skips two page counts per step (196). A smaller threshold passes. Bisect to adjacent sizes and require actual out-of-space failures. |
| `stub/launch-times` | StubLaunchTimes.cs:12 | misleading | Any first request counts as head and duplicate marks overwrite timestamps. Only unchanged launch to node has a limit. Check request path, first marks and order. |
| `stub/plan-bounds` | StubBoundsLaws.cs:13 | weak | A silent read past input returning exit 1 passes. Check accesses against the actual length. |
| `stub/update` | StubLaws.cs:975 | fragile | Server time is fixed, stub.puck:860 reads real seconds. Correct updates fail after the shared fixture expires (ReleaseVectors:16). Control both clocks. |
| `node/real-time` | NodeLaws.cs:561 | fragile | Descheduling between tick and elapsed reads distorts a two-second rate. Bracket samples, repeat and report uncertainty. |
| `chain/mismatched-tick` | BoundaryLaws.cs:139 | double | Same 1 versus 2 as chain/refuse-gap (InputVectors:151). Input.cs:246 rejects before payload matters. Reverse the mismatch to catch a one-sided comparison. |

## Repeating the checks

Copy [worlds-codex.txt](worlds-codex.txt) to `bootstrap/Laws/planted/` in a scratch checkout. Build Release and run Puck.Laws `--plant --jobs 1 worlds-codex`. The stock command stopped before planting on a clean failure in `x86/last-word-over-the-edge`. Its fallback can also credit unrelated laws and omits m2, lease, recording, prepare, report and state prefixes (Planting.cs:54).

I used a temporary caller of Planting’s Read, Tree.Ready, Plant and TakeOut. Each batch first passed clean. For each change I ran just the listed names via Confined.Run with PUCK_LAWS_PLANTED=1 and repeated `--law NAME --require NAME`, requiring exit zero and the full count. W01–06 ran at 4c6d034301, W07–16/19–21/23 at 5b86e0f9b5, W17–18/25–27/30–33 at 377111c01e, W01 again and W22/24/28–29/34–36 at f1e632231b, W37–42 at 0aece89ae4. Only review files differ. W01 also passed node/memory’s independent allocation checks and node/snapshot. W24 also passed m2/replay.

A, B and C used isolated data with unchanged binaries. For A, take one current m2/replay output, duplicate its .about under a and b filename prefixes, keep machine and lines (100), empty both .lines and update their digests. B leaves spec/vectors/image empty. C copies the public test fixture into src/stub/root.puck with two spaces after commas.

## What a green total leaves open

The lead reports no run today on either OS for m2/agree, stub/defender and (outside worlds) pe/defender. Here the first had no evidence directory and the second could not confirm scan coverage (PeLaws.cs:483–486). The latter honestly abstained. A selector disappearing for any reason can also be called Defender quarantine (StubLaws.cs:1106). Require a confirmed cause.

A printed “2 agree, from 2 machine(s)”. Changing b to one byte and updating its digest failed at line one. With `--first-failure --law m2/agree --law stub/pkm-check` on that mismatch I got “1 of 2 laws hold” without a single pass. Runner.cs:156,241 counts untouched laws by subtraction. Count completed passes. An ordinary “not run” returns success unless required. A slow skip is separate.

I found no processor-bit omission. The real-disk parent checks ChildRun.Held(1). channel/linux-directory-sync reports missing strace, checks four file sequences and child exit, but never checks its law total (StoreLaws.cs:57–72). Require exactly one. Planting.cs:54’s substring filters can pick up other groups by accident.

## Missing coverage

Require the same 10,000 inputs on all four charter machines through layout changes. Test an actual authority transfer across live peers, including duplicate and reordered events, nonzero epochs and competing updates during restart. The node currently refuses ports and takeover and produces unsigned prepare and report bodies (src/node/README.md:136–139). Check persistent storage recovery after power loss between write and directory sync.
