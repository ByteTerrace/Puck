| Verdict | Laws |
|---|---:|
| sound | 85 |
| vacuous | 3 |
| circular | 2 |
| weak | 41 |
| misleading | 12 |
| fragile | 2 |
| double | 2 |
| **Total** | **147** |

# Frames

I reviewed all 147 matching names in the 1,177 returned by `--list` at ebc8822b07. Unlisted laws are sound for their stated, limited checks. File references start in `bootstrap/Laws`, except Compare.cs in `design/probes-spec`.

Of 62 findings, 44 laws passed with a planted fault on Windows (RTX 4070), 16 are source readings marked “Read”, and two repeat byte-identical cases. Each FC number names one change in the adjacent lists. A local driver called Planting.Tree to build and plant one copy, Confined.Run for exact `--law` selections, then Planting.Tree to restore and verify the copy.

To use the stock tool, copy the lists to `bootstrap/Laws/planted` in a disposable Release checkout. From vNext run `dotnet bootstrap/Laws/bin/Release/net11.0/Puck.Laws.dll --plant --jobs 1 FC01`, substituting the desired ID. Check the named law separately under confinement. The stock search may credit a different law. For FC36 and FC38 use Confined.Run with PUCK_LAWS_PLANTED unset. With it set even clean runner/peak-bound failed because Runner.cs:204 disables memory judging.

## Findings, most serious first

- **vacuous** · `os-win/motion` (WinDeskLaws.cs:204). FC01 withheld every draw slot. Empty comparisons leave “world uneven by 0”, good enough once in five reports. Require 299 valid pairs and measure the moving shape.
- **weak** · `gpu-win/present` (WinLaws.cs:173). FC37 erased starts. Median and maximum gaps were both 0. FC04 left one pixel time, zero intervals, so starts alone counted. FC05 erased draw completions, cost 0 throughout. FC03 printed “nothing” for 293 timed frames on rerun (4.7/16 processors busy elsewhere). The first run failed on a 166 ms gap (13.8/16). Require valid increasing starts, sample counts per segment and independent source checks.
- **vacuous** · `probe/image-import-extent` (Compare.cs:76). FC13 excluded import slots from extent. Byte 104 belongs to the first export’s text offset. Import count is at 72 (spec/image.md:34). Both readers refuse for the wrong reason. Keep probe/image/refuse-import-extent, which caught FC13 (PKM01 instead of PKM12).
- **vacuous** · `runner/planted-stand` (PlantingLaws.cs:8). FC26 read `*.bug`. “0 bugs to plant” passed. Require known list names, nonempty entries and matching law selectors.
- **misleading** · `step4/windows`, `step4/windows-pad` (WinDeskLaws.cs:226,318). FC01. Moves (292) reads logged positions from the latest slot even when the renderer got null. Compare changed pixels with those positions after each stick move.
- **circular** · `step4/windows-live` (WinDeskLaws.cs:238). FC07 swapped stick axes. Model and replay both trusted the resulting recording (154 ticks, 103 active). Only the final live checkpoint is compared despite “every tick”. Assert directions from injected keys and collect live tick hashes.
- **weak** · `os-win/scheduler` (WinSchedulerLaws.cs:16). FC01. Finding “shown tick” proves neither a nonzero tick nor the slice on screen. Match a capture after resize to a submitted tick.
- **misleading** · `step4/linux`, `step4/gamescope` (Step4LinuxLaws.cs:130,307). Read. FC01 leaves the X coordinate increasing in the log. The nested run inherits this check. Verify the shape moves in the actual window.
- **misleading** · `gpu-linux/switch` (GpuLinuxLaws.cs:666). Read. FC01 still advances held after three submissions (frames.puck:192–200). Seven scene numbers need no matching pixels. Check each scene’s distinctive output before retiring its predecessor.
- **circular** · `frame/color-write-after-write` (BoundaryLaws.cs:72). FC41 made Encode discard every barrier. Comparing it with a second encoding of its own output passed. Assert the decoded second pass has the required barrier against fixed bytes.
- **weak** · `present/after-switch` (LayoutVectors.cs:145). FC40 decoded the invalid previous half as current. Both halves are identical. Give them distinct values and check current directly.
- **weak** · `runner/writes-in-one-place` (ScratchLaws.cs:19). FC20 left a sibling file in out/laws. The watcher counted 854 entries and excused the entire prefix. Isolate the child’s root and reject any leftovers.
- **misleading** · `runner/any-cache` (RunnerLaws.cs:111). FC38 skipped both environment overrides. Still printed 96 and 4 MiB as requested. Have each child report its observed GC setting and check it.
- **weak** · `gpu-linux/present` (GpuLinuxLaws.cs:219). Read. With FC37 the law converts missing starts into zero gaps at 313. Missed vblanks depend on late starts while late pixels are printed only. Require increasing starts and account for every missed refresh independently.
- **misleading** · `gpu-linux/finish-slow-worker` (GpuLinuxLaws.cs:751). Read. FC28 never reports done. The loop also exits on timeout (811), then checks only thread death and call count. Require success before unmapping.
- **weak** · `os-win/resizing` (WinDeskLaws.cs:330). FC43 stalled rendering at frame 315. The first run failed on final size (13.7/16 processors busy elsewhere). The repeat passed with a 2,217 ms gap (11.9/16). Require frame progress during the drag.
- **misleading** · `os-win/minimized`, `os-win/minimized-silent` (WinDeskLaws.cs:390,394). FC33 requested a 500 ms wait on try three. Gaps of 3,549 and 3,580 ms passed after division over 183 and 187 retries. Bound each wait directly.
- **weak** · `step4/replay`, `step4/replay-silent` (Step4LinuxLaws.cs:331,459). FC23 drew only current ticks and FC02 fixed blends at half. Both laws matched 600 states and four pictures. Moving captures may fit any eighth tick from −10 to +4. FC21 reported longest gaps of 50,181,800 and 18,071,800 µs for playback under 14 seconds. Check sub-tick phase and bound gaps by elapsed time.
- **weak** · `step4/gamescope-replay` (Step4LinuxLaws.cs:463). Read. Inherits the replay phase tolerance (FC23). Assert a fractional position and check the nested child’s exit.
- **weak** · `gpu/forms` (GpuValueLaws.cs:315). FC27 refused popcount. Passing count fell from 740 to 739 because GpuForms.cs:128 filters refusals. Require the supported operation list independently.
- **weak** · `gpu-win/resource-barriers` (WinLaws.cs:311). FC22 skipped barriers after pass zero. The RTX still returned the expected colours. Check the recorded dependencies and scopes.
- **weak** · `gpu-win/validated` (WinLaws.cs:319). FC22 produced zero synchronization reports. The first run failed the 150 ms gap bound (15.5/16 processors busy elsewhere). The repeat passed (8.3/16). Include a known detectable hazard as a control and check barrier emission directly.
- **weak** · `gpu/compute-dispatch` (GpuLaws.cs:213). FC15 emitted one invocation per group instead of 64. control.pir:46 discards every result. Read back one distinct value per invocation.
- **weak** · `gpu-linux/resource-barriers` (GpuLinuxLaws.cs:545). Read. FC22 can preserve the sampled colours. Even validation can miss this omission (comment at 652). Verify barrier calls and scopes independently.
- **weak** · `gpu-win/shape` (WinLaws.cs:128). FC02 fixed every blend at one half, the only interpolation tested. Read back quarter and three-quarter draws.
- **weak** · `gpu-linux/shape` (GpuLinuxLaws.cs:149). Read. Every interpolation uses 32768, so FC02 fits. Test asymmetric fractions.
- **weak** · `gpu/pace-bounds` (GpuPaceLaws.cs:374). FC39 broke the cap while locked. The year-ahead anchor is ignored because the fixture sets no clock (gpu.puck:1402). Assert phase lock before checking that bound.
- **weak** · `frame/refuse-kind` (PlanVectors.cs:201). FC24 admitted kind 3. Its graphics shaders fail the compute stage check with the same FRM06. Use valid compute stages and check the field.
- **weak** · `frame/refuse-source` (PlanVectors.cs:202). FC16 dropped the destination end check. Five floats also overrun constants, still FRM07. Overrun each end separately.
- **weak** · `probe/ports-typed-export` (Compare.cs:99). FC14 changed a sampled export to an event. Only size is compared. Assert name, kind, layout and offset too. Deleting the export stopped discovery at BoundaryLaws.cs:107.
- **misleading** · `gpu/startup-paced` (GpuPaceLaws.cs:289). FC06 forced a wait for n−2 before lock. The law models that decision itself. It promises both modes but iterates one nonzero cycle (295). Exercise the production wait with and without a mode.
- **weak** · `gpu/completions-pace` (GpuPaceLaws.cs:259). FC10 trusted one interval instead of eight. Check acquisition on each return, including a noisy first pair.
- **weak** · `gpu/scanout-trust` (GpuPaceLaws.cs:87). FC11 removed the rejection of nonzero times at or before start. Add otherwise valid observations straddling start.
- **misleading** · `os-win/times` (WinDeskLaws.cs:55). FC08 stamped microseconds. Twenty keys about 6 ms apart spanned “125000 ms”. Fifteen distinct values suffice. Bound the span by independent send and receipt times.
- **weak** · `os-win/input` (WinLaws.cs:140). FC08. The log gave 10,000 ms for 19 ordered events. Include a measured pause across ring wrap.
- **misleading** · `os-win/companions` (WinDeskLaws.cs:96). FC12 discarded queued messages without dispatch. All 12,000 posts still succeeded. Require a reply from a second window on that thread.
- **weak** · `os-win/buttons` (WinDeskLaws.cs:147). FC09 suppressed every press. Assert a down inside followed by exactly one up outside.
- **weak** · `os-win/keys` (WinDeskLaws.cs:37). FC29 forced w uppercase. The assertion folds W to w. Set or observe Shift and Caps Lock, check both cases.
- **weak** · `os-win/waits` (WinDeskLaws.cs:115). FC25 halved waits. A supposed 4 ms loop managed 415 and 400 pumps/s. Time uninterrupted waits and bound both ends.
- **weak** · `os-win/drag` (WinDeskLaws.cs:178). FC34 swallowed caption presses. The pad still worked. Require a change in window coordinates during the hold.
- **weak** · `os-win/alt` (WinDeskLaws.cs:161). FC42 inserted a 350 ms wait on system key down. Only the last one-second report is bounded. Check every interval covering the key.
- **fragile** · `os-win/display` (WinDeskLaws.cs:77). FC35 always returned 60 Hz. DWM was 16.668 ms here. On multiple monitors the comparison disappears. Exercise two rates with a monitor-specific witness.
- **weak** · `runner/argument-count` (RunnerLaws.cs:311). FC17 allowed MappedModules.Call to take extra arguments. Test both directions at each entry point.
- **weak** · `runner/peak-bound` (RunnerLaws.cs:48). FC36 exempted slow laws from retained-memory limits. Include a leaking slow law.
- **weak** · `runner/filter-any` (RunnerLaws.cs:22). FC18 matched prefixes only. The gpu/ filter already finds draw. Query draw alone. runner/names-one-law caught it.
- **weak** · `runner/required-prefix` (RunnerLaws.cs:482). FC19 made an interior match mandatory too. Include an unavailable x/gpu/example beside gpu/example and require only gpu/.
- **weak** · `gpu-linux/on-time` (GpuLinuxLaws.cs:452). FC30 doubled the tolerance. Test both sides of a quarter-cycle error.
- **weak** · `gpu-linux/skips` (GpuLinuxLaws.cs:464). FC31 carried backoff over a rebuild. Switch builds just after two fruitless skips and require a fresh allowance.
- **weak** · `os-linux/window` (OsLinuxLaws.cs:341). Read. A close atom interned but never handled passes. Send WM_DELETE_WINDOW and require a close event.
- **fragile** · `os-linux/display` (OsLinuxLaws.cs:686). Read. Without external readings a constant reduced rate passes. On mixed displays the first KDE match may be another output. Identify the monitor and require an independent rate or report the missing comparison.
- **weak** · `os-linux/input` (OsLinuxLaws.cs:506). Read. Zero timestamps give a printed 0 ms for a valid sequence. Space two events and check the span.
- **weak** · `gpu-linux/validated` (GpuLinuxLaws.cs:612). Read. One unwatched instance can hide behind present’s warm-up. Four banners suffice across five instances. Require validation for each measured instance.
- **weak** · `gpu-linux/steam-layers` (GpuLinuxLaws.cs:898). Read. Two lost feature fields compare equal as empty strings. Require both parses. MangoHud failure after insertion is informational.
- **weak** · `gpu-linux/mangohud-replace` (GpuLinuxLaws.cs:940). Read. Seven runs can retire swapchains without MangoHud. Require its insertion on all eight.
- **weak** · `gpu-linux/gamescope` (GpuLinuxLaws.cs:519). Read. A child dropping os-linux/ can still print the required summary substring. Check exit and the exact set of passes.
- **weak** · `runner/desktop-turns` (RunnerLaws.cs:248). Read. On native Linux a process-local lock can pass because the cross-process check returns without Windows interop. Use a native competing process.
- **double** · `probe/input-sample-axis`, `probe/image-short-magic` (Compare.cs:89,83). Input bytes match probe/input/refuse-sample-axis and probe/image/refuse-short-magic respectively (compared directly). Mishandling the other axis or a six-byte header escapes both copies. Vary those cases.

## What the totals hide

Release build, then exact selections on ebc8822b07 gave 112 passes, 12 failures and 23 unavailable. With desktop, virtual bus and Defender access all 13 affected cases passed on 0dcf790def. All review revisions share identical law and engine sources. Of the lead’s 43 unavailable on 7aff952d79, 22 belong here, the same 14 gpu-linux, four os-linux and four step4 cases left here. I could identify no permanently unrun law among those 22. Steam Machine runs include 03f8b3b0a8 and 8340ad7939, with validation in ae943ad8eb, X loss in 323bddef6d and nested replay exercising a failure in 5ff85b5edf. I did not run Linux. The on-time, skips and block laws also run on Windows.

The reported wrong offset was already fixed by 671817cddd. WinLaws.cs:198 reads k_source at 116. Alone with `--law gpu-win/present --require gpu-win/`, present reported IMAGE_FIRST_PIXEL_OUT for 293 frames. Still, any nonempty VK_INSTANCE_LAYERS excuses pacing faults (180). A covered session can turn two bad sessions into “not run” (188). Check coverage separately from validation errors (334).

The control runs distinguish these misses from holes across the suite. gpu/scanout-trust caught FC03 on present 1 (source 0, expected 1). gpu/completions-off-grid caught FC32 (50 µs error). Replay caught FC37 (zero mean) and FC01 (no shape at tick 60). The missing slot skips pushes at gpu.puck:2247 and suppresses drawing at 2345, while frames.puck:230–238 skips zero world times and 267–280 independently logs positions.

On clean Windows, `--first-failure --law gpu-linux/shape --law runner/filter-any --require gpu-linux/` printed one failure, zero pass lines and “1 of 2 laws hold”. Runner.cs:155 breaks early and 242 subtracts failures from all selected laws. Count passes directly and report unreached laws. With just `--law gpu-linux/shape`, zero ran and exit was 0. Planting.cs:337–344 accepts that as no detection. Require evidence that the targeted law ran.

## Missing evidence

M7 needs an independent per-machine trace linking declared passes, actual frame-thread work and scan-out, including real Gaming Mode. The FIFO counts in gpu/no-clock-pace come from its own simulation. GpuLaws.cs:235 silently drops spill checks without matching statistics. Report availability per counter. Track unconstrained lanes and test production shaders alongside the NoContraction variants used in gpu/values and gpu/values-new (GpuValueLaws.cs:185). M2’s 10,000 ticks across four machines remain outside these 600-tick checks. Test Linux process cleanup and aggregate limits separately from the Windows job (Confined.cs:26–60).
