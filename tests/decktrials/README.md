# Trials of the Humble Gaming Deck

[`src/std/emulators/humblegamingdeck`](../../src/std/emulators/humblegamingdeck/README.md) against others: against itself, and against what others
published about the real machine.

## Without any file

    puckc check --program humble-gaming-deck

[WildPromises](wildpromises.puck) makes [cartridges by chance](wildcartridges.puck) and runs each on two machines, one tick by
tick and one the fast way, and they have to be the same to the last bit after every piece. The programs in them use
registers, banks and interrupts far more than games do. Every now and then the processor is put somewhere else, since a
program by chance soon runs in a circle. It also has the digests of what the plain way made of twenty of them, so nothing
changes unseen. Where a change is meant, first pass the files below, and then take the new numbers.

| Seeds from | have |
|---|---|
| 0 | NROM, MMC1 and MMC3 |
| 1, 2 and 3 times 2^32 | UxROM, CNROM and AxROM |
| 4 times 2^32 | an MMC1 with up to 512 KiB of programs and 32 KiB of memory, which change with the lines of the picture |
| 5 times 2^32 | little loops, of which some only wait and others only look so |
| 6 times 2^32 | programs that ask how far the picture is, and change it on the way |

Whether they would find a mistake is worth a try now and then: put a small one into a copy of `deckrunners.puck` or
`decklines.puck`, and run a few hundred of each. Some show only once in a thousand.

The interpreter gives these up for their length. Machine code and WebAssembly run them to the end.

## With files

No cartridge of anybody is in the checkout. The program takes them by path:

    puckc link tests/decktrials src/std/emulators/humblegamingdeck --platform linux --out-file out/decktrials
    out/decktrials coin 0 AccuracyCoin.nes

| Command | What it does | With |
|---|---|---|
| `steps <file>...` | takes each step and compares registers, memory and every cycle on the bus | the files in `nes6502/v1` of [SingleStepTests](https://github.com/SingleStepTests/65x02) (MIT) |
| `log <nestest.nes> <nestest.log>` | compares each line | `nestest` |
| `verdicts <phase> [option] <cartridge>...` | reads a signed report at `$6000` or a known cartridge's own result | blargg and `nestest` |
| `verdicts <phase> --probe <cartridge>...` | runs the specific checks below for programs that need input or inspection | each named image must have a probe and match |
| `verdicts <phase> --corrected <cartridge>...` | runs the corrected diagnostics below on private copies | each named image must have a correction and pass |
| `pal-apu <phase> <ten cartridges>` | checks the ten distinct titles, the result at `$F8` and the final word on screen | `pal_apu_tests` |
| `coin <phase> <AccuracyCoin.nes>` | runs all of its tests and names what fails | [AccuracyCoin](https://github.com/100thCoin/AccuracyCoin) (MIT) |
| `verdicts-plain`, `pal-apu-plain`, `coin-plain` | the same, tick by tick | |
| `boards`, `boards-plain` | compare the startup and state of 15 cartridges, by relative path | run from the collection directory |
| `reference <phase>`, `reference-plain <phase>` | compare four original cartridges with the recorded ares v148 results | run from the collection directory |
| `compare`, `compare-plain` | compare 71 frames of video, CIRAM and audio register state for each of the 102 images without a verdict | run from the collection directory |
| `lockstep <seed> <pictures> [--pal] <cartridge>...` | runs both ways beside each other with buttons by chance, or with only Start for the seed 0 | any |
| `wild <first seed> <count> <pictures> [--pal]` | the same with cartridges by chance | nothing |
| `speed <pictures> <cartridge>...`, `speed-heard` | pictures a second on one core, without and with the samples | any |
| `hear <ticks> <cartridge>` | writes 800 samples of 16 bits for each sixtieth of a second, 48,000 in a second | any |

The phase sets the initial alignment of the processor and picture clocks. Run `verdicts` and `coin` at phases 0 to 3
on NTSC and `pal-apu` at phases 0 to 4 on PAL. Where `lockstep` or `wild` finds a difference, it looks for the shortest
piece that has it, and tells the instructions in front of it. Use `lockstep 0 120 --pal` followed by the cartridge
paths to compare both runners on PAL, even for a file without a region.

The iNES headers of `5-MMC3`, `6-MMC6` and `6-MMC3_alt` are identical. Give the chip after the phase for
each group that needs it. The same flags work with `verdicts-plain`.

    out/decktrials verdicts 0 mmc3_test_2/rom_singles/5-MMC3.nes
    out/decktrials verdicts 0 --mmc6 mmc3_test/6-MMC6.nes
    out/decktrials verdicts 0 --mmc3-alt mmc3_test_2/rom_singles/6-MMC3_alt.nes
    out/decktrials verdicts 0 --mmc3-alt mmc3_irq_tests/5.MMC3_rev_A.nes

MMC6 has no RAM at `$6000`. The trials observe the program's writes there, including its signature and status.
The processor still reads the open bus. A missing status cannot count as success.

From the root of the NES test ROM collection, run the linked executable with `boards` and again with
`boards-plain`. The paths distinguish the two versions of `mmc5test.nes`. Each case checks the board and
reset vector, runs 120 frame intervals at phase zero with Start held for intervals 60 through 63, and rejects
a jammed processor. Its digest covers the image, the processor and picture registers sampled after each interval,
and the final memories and picture. These are regression values from the tick-by-tick machine. The MMC5 cases
use that machine in both commands. No digest counts as a cartridge's own verdict.

The PAL audio tests leave the region byte at zero. The dedicated command selects the PAL console and takes all
ten files in any order. In a shell that expands wildcards, run it from the collection directory with
`out/decktrials pal-apu 0 pal_apu_tests/*.nes`, adjusting the executable path as needed. A repeated title,
an unfinished screen or a result byte other than 1 fails the suite. For the broader collection,
`verdicts 0 --pal` selects the same timing and checks the title and both results for each known PAL test.

[DeckReports](deckreports.puck) identifies the exact images in collection revision `95d8f621` by
`MulCrc` of the file with seed zero. The digest selects how to run the test and read its answer.
It cannot make a test pass. This keeps renamed files working and prevents a menu, a partial line or
a different program with the same file name from supplying a verdict. A signed report takes precedence.

| Images | Test | Evidence for success outside `$6000` |
|---:|---|---|
| 16 | 2005 APU and PPU tests | `$01` on row 5 and 1 at `$F0` |
| 42 | Branch timing, MMC3 IRQ, sprite hit and overflow, VBL/NMI and PAL audio | Matching title and region, `PASSED` and 1 at `$F8` |
| 6 | CPU dummy reads, three DMC DMA tests and two controller tests | The test name followed by `Passed`. For `test_buttons` press and release the eight buttons in order |
| 2 | `dma_2007_read` and `double_2007_read` | A full set of rows and its corresponding checksum from the test source |
| 2 | `blargg_nes_cpu_test5` | The completed eleven groups without a failed opcode |
| 1 | `cpu_timing_test6` | Both heading lines and `PASSED` |
| 1 | `nestest` | Start at `$C000` and check that `$02` and `$03` are zero at the final RTS at `$C66E` |

To check the failure path, run `5.MMC3_rev_A.nes` on standard MMC3 and `6.MMC3_rev_B.nes` with
`--mmc3-alt`. Expect failures 3 and 2 respectively. The two `read_joy3/count_errors` programs measure
errors or conflicts in 1,000 reads. The command shows those counts and leaves the result unresolved.
Other images without a recognized report get a best-effort dump of the first name table.

## Interactive programs and rendered results

[DeckInteractions](deckinteractions.puck) checks the following results in `verdicts` and `verdicts-plain`.

- `stress/NEStress.NES` selects CPU, advances through four pages, returns to the menu and advances through
  three PPU pages. Each page must have the right title, prompt and denominator, with the score at `$30`
  matching the screen. The cartridge has 11 items on the first PPU page, while the assembly beside it lists 9.
  The sound and controller pages have no points.
- `other/test28.nes` can stop before it accepts input. Require the terminal loop, the encoded failure title
  and the bus conflict code at `$FB`. Other outcomes stay unresolved.
- `scanline/scanline.nes` and `scanline-a1/scanline.nes` have the same contents. Their name tables always
  contain stars. The test says visible stars indicate errors. Check the six star columns on four consecutive
  pictures in each of the three bands. Require the header and the adjacent rendered text as well.
- `other/2003-test.nes` shows a measurement after rendering. The number must agree with `$02`. The word
  `READY` gives no criterion for accepting that number.

For the following checks use `verdicts 0 --probe` followed by the paths, and repeat with `verdicts-plain`.
Both take phases 0 through 3. An unsupported file fails the command. A match verifies only the behavior
listed here. In a collection run these matches leave the whole cartridge unresolved. For NEStress the
controller probe is separate from its scored tests.

| Files relative to the collection | What the probe checks |
|---|---|
| `240pee/240pee-bnrom.nes`, `240pee/240pee.nes` | A changes the menu and Start restores it |
| `exram/mmc5exram.nes` | Execution in ExRAM and the progression of six raster bars |
| `m22chrbankingtest/0-127.nes` | All 128 VRC2a pattern bank transitions in order, including wrap |
| `MMC1_A12/mmc1_a12.nes` | Four directions change the delay in RAM and on screen. The test selects the SNROM wiring named in `linkfile.txt` before the first cycle |
| `mmc5test/mmc5test.nes`, `mmc5test_v2/mmc5test.nes` | Scrolling and reversal in the first, bank order, pattern tables, sprite size, ExRAM and fill selection in the second |
| `other/oam3.nes`, `other/TEST.NES` | Directional input changes the selection and returns it to its original value |
| `PaddleTest3/PaddleTest.nes`, `vaus-test/vaus-test.nes` | Three dial positions, button input and on-screen indicators on ports 1 and 2 respectively |
| `scrolltest/scroll.nes` | With independent picture reset, check interrupts, rendering, position and speed after Right, Down, Left and Up. Its first write to PPUCTRL comes during NES warmup and it then waits for an interrupt forever on a cold NES |
| `soundtest/SNDTEST.NES`, `volume_tests/volumes.nes` | Register editing and channel selection in the first, the three DAC baselines and peaks after pressing A in the second |
| `stress/NEStress.NES` | The I/O page shows A and Right pressed together and released |
| `tvpassfail/tv.nes` | Start and A cycle through the display tests. The viewer still judges the display |

### Reference comparisons

Run the following from the collection directory, repeating for phases 1, 2 and 3. Each command requires
all four original files and fails on a missing, refused, unrecognized or mismatched image. The reference
commands read the same unmodified bytes as the normal verdicts command. A match means the emulators
agree, even when both display a failure.

    decktrials reference 0
    decktrials reference-plain 0

The recorded values come from ares v148, NTSC-U. To reproduce them, use the Action 53 board for
`other/test28.nes` and vertical NROM for the other three. Begin at power-on with a gamepad on port 1.
Count frames from 1. For each capture, compute IEEE CRC-32 over the 256 by 240 visible palette indices
in raster order, two little-endian bytes per pixel, before conversion to RGB. In the ares framebuffer
these are columns 16 through 271 on rows 0 through 239.

| Original cartridge | Reference observation |
|---|---|
| `other/test28.nes` | Frame 90 shows the failure title and code 2 at `$FB`. The processor is in the loop at `$C31D`. Check the screen and the bytes at `$BFF8`, `$FFF7` and `$FFF8` together. |
| `scanline/scanline.nes` and `scanline-a1/scanline.nes` | Frames 91–102 repeat a four-frame sequence. One picture per period shows two star pixels at (200, 59) and (200, 83). Allow a cyclic shift of the starting frame and require all twelve full pictures in order. |
| `stress/NEStress.NES` | Frames 228, 334, 440, 546, 758, 864 and 970 show cumulative scores 15, 29, 42, 48, 11, 11 and 12. Check the seven pictures, titles, denominators and scores in RAM. |

For NEStress, wait 90 frames, tap Select twice, then tap Start and wait 90 frames for each page.
Between CPU and PPU, tap Start and wait 90 more frames to return to the menu. Each tap holds the
button for four frames and releases it for twelve.

### Comparing the 102 cartridges without a verdict

Run these in the collection directory. Each command checks the entire list in `DeckTrials.captures`.
A different file, a refusal, or any difference in the three traces fails the command. A missing file
stops it. The output names every differing trace and gives its observed CRC in decimal. A match is
an observation over a particular interval and input sequence. These commands leave `verdicts` unchanged.

    decktrials compare
    decktrials compare-plain

The references come from the Famicom core of ares v148. Use a fresh machine, two gamepads,
phase zero in Puck, early video writes enabled and CPU RAM, CIRAM and sprite RAM filled with
`$FF`. Use PAL for the five rows marked `pal`, NTSC-U for the rest. Select the iNES mapper,
with SNROM for `MMC1_A12` and EWROM for MMC5 in ares. For the 48 KiB NROM image, the capture
host maps `$4800–$FFFF` to program offsets `$0800–$BFFF` because stock HVC-NROM lacks this window.
That case compares the CPU and PPU with the supplied wiring. It cannot verify the wiring independently.

Number frames from 1. Press Start on port 1 during frames 98–101 and A during 122–125.
Release everything else. At the end of every frame from 80 through 150 inclusive, record

- The picture CRC as above. For PAL take columns 18 through 273, exchange emphasis bits 6 and 7,
  and use palette index `$0F` for the blank top row and outer two columns on both sides.
- The CRC of the first 2048 bytes of physical nametable RAM (CIRAM).
- The two pulse timer periods after sweep, triangle period, noise period in CPU cycles, DMC period
  in CPU cycles and DMC output level, in that order. These samples do not compare audio waveforms.

For each stream compute IEEE CRC-32 over all values in order as unsigned little-endian 32-bit words.
Each row contains the CRC of the original file including its header, then the three stream CRCs.
Do not shift animations or ignore changed pixels. Different reset timing, sampling instants or
board models can give different traces even when the software reaches the same result.

The MMC5 bank probe checks the [hardware results for 8×8 sprites](https://sourceforge.net/p/fceultra/bugs/787/)
separately. After Start, reads through `$2007` should show banks 0 through 7. ares v148 instead
reports 8 through 11 twice. The comparison retains that difference.

### Comparing the 74 cartridges accepted by both Puck loaders

    decktrials port
    decktrials port-plain

Run these from the same directory. Each command compares the recorded C# Puck traces and a fresh
vNext run with ares v148. Each row with a `previous` triple in `DeckTrials.captures` belongs to this
set. The three numbers are the old video, CIRAM and sound CRCs in the order described above.
The command reports each emulator's differences independently and fails unless vNext matches
all three traces on all 74 original images.

Use the same power-on fills, gamepad inputs and sample frames as for `compare`. Start all three
machines with dot zero of the first even frame next, and end each frame immediately before
the next line zero. The C# core counts the next dot and vNext counts the last completed dot.
Keep the usual power-on position for `compare` and for play.

The C# core runs NTSC only. Use NTSC-U throughout this comparison, including the four PAL files.
For those rows `ntsc` is the ares control and `expected` remains the PAL reference for `compare`.
Matching a stalled program counts as a trace match. For example, check MMC1 A12 separately
with the delay probe to see whether the display responds to the pad.

### Corrected diagnostics

From the collection directory, run each command at phases 0 through 3, then repeat with `verdicts-plain`.
The first command preserves the failures of the original images. The second runs modified copies in memory
and labels their results separately. It rejects unknown images. No file is written back. The scroll probe
uses the original program and selects the equivalent of `--text region=famicom` in the world.

    decktrials verdicts 0 other/test28.nes scanline/scanline.nes scanline-a1/scanline.nes stress/NEStress.NES
    decktrials verdicts 0 --corrected other/test28.nes scanline/scanline.nes scanline-a1/scanline.nes stress/NEStress.NES
    decktrials verdicts 0 --probe scrolltest/scroll.nes

- In `test28`, the routine at `$041A` expects bank 0 at `$8000` while only bank 31 at `$C000`
  supplies the next required `$FF` byte. Mode zero selects adjacent banks. The replacement selects 0/1,
  writes `$FF` against ROM `$00` to get 30/31, then writes `$00` against ROM `$FF` to get 0/1 again.
  After this check the probe drives the menu and compares both halves for all 32 inner register writes
  at each selection. It does not judge the manual reset test.
- Both copies of `scanline` budget 512 cycles for OAM DMA. The halt and possible alignment consume another
  one or two cycles. Moving the first loop's two-cycle NOP across the background-disable write gives it six
  more dots of margin. The re-enable time, subsequent bands and pixel checks stay the same.
- In `NEStress`, the first sprite overlaps the score at Y = 200. The negative collision test uses blank
  space at Y = 176 so the later test can move the sprite to Y = 80 and the overflow test can use nine sprites.
  All three readback loops select each OAM address explicitly, with wrap for the displaced DMA. Only the
  expected attribute bytes have bits 2 through 4 cleared. The cumulative maxima include all five checks,
  so the PPU pages must score 11/11, 16/16 and 17/17.

An empty comparison, a refusal, a missing verdict or an unfinished AccuracyCoin run fails the command. The
AccuracyCoin table must have 144 distinct results. `log` compares the line and dot of the next PPU access as well as
the processor registers and cycle. `lockstep` and `wild` take 1 to 1,000,000 cartridges and 1 to 100,000 pictures each.

`nestest` and the cartridges of blargg are in [a collection of such tests](https://github.com/christopherpow/nes-test-roms)
that does not say under which license.
