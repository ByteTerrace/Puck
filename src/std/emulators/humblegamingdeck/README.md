# Humble Gaming Deck

A machine that plays the cartridges of the Nintendo Entertainment System, cycle by cycle, with the picture dot by dot. It
is a part of the engine that any world can take, and a [world](../../../../worlds/humblegamingdeck/humblegamingdeck.puck) that plays a file which you give
it. No game is here.

## Playing

    puckc run worlds/humblegamingdeck --data cartridge=game.nes
    puckc page --serve

The second command gives a page at `http://127.0.0.1:8080/?play=humblegamingdeck` that asks for the file.

For mapper 4 the machine uses MMC6 with NES 2.0 submapper 1 and alternate MMC3 with submapper 4. When the
file leaves the chip unspecified, the machine uses standard MMC3. Add `--text mapper4=mmc6` or
`--text mapper4=mmc3-alt` to the first command to choose another chip for such a file. Each choice has its own
place for saves. MMC6 has 1 KiB of memory in two separately protected halves, mirrored from `$7000` to `$7FFF`.

A file marked PAL selects the PAL console. For a file with a missing or incorrect region, add `--text region=pal`
or `--text region=ntsc`. Use `--text region=` to follow the header again. Changing the region restarts the
machine with the same battery. The processor, picture unit, sound and cartridge all follow the selected clock.

Use `--text region=famicom` for NTSC with independent picture reset. The picture unit is ready when the
processor starts and keeps running through reset. This models the register behavior, with no analog startup
delay. In particular, `scrolltest/scroll.nes` enables NMI immediately and needs this setting to boot.

The loader accepts the padded 48 KiB [NROM-368](https://www.nesdev.org/wiki/NROM-368) layout and mirrors
small AxROM pattern RAM in whole 1 KiB windows. It accepts a damaged fourth signature byte of `$1B` only
on a plain 32 KiB NROM with no extra header fields, exactly the declared length and all three vectors
pointing into program ROM. The input file stays untouched.

| The old pad | Keys | A gamepad |
|---|---|---|
| the cross | the arrows, or W, A, S and D | the stick or the cross |
| A | X or K | the lowest or the right one of the four buttons |
| B | Z or J | the left or the upper one |
| Start | Enter | the small one on the right |
| Select | the right Shift, or Backspace | the small one on the left |
| Reset, on the console | R | |

A second gamepad is the second player. What the battery of a cartridge keeps is saved with the world, and stays when you
play another cartridge, for the last eight. `--data battery=game.sav` brings a save from another program, once, and starts
the game anew with it. `--export kept=game.sav` takes one out. The file holds exactly the bytes of battery memory,
including trailing zeros. With a nonempty file of the wrong size the console waits and shows a message. Supply the
right file or remove the input with `--data battery=` to resume. An empty input leaves the battery alone.

The machine keeps its own time. The world shows the last whole picture 60 times a second. With NTSC it sometimes
finishes two pictures in one world tick. With PAL it shows a picture twice about once every six ticks. Read
`deck.machine.picture.count` before and after a tick to tell how many finished. The sound plays through in either case.

| Console | Master ticks per second | Ticks per CPU cycle | Ticks per dot | Dots per line | Lines | Pictures per second |
|---|---|---|---|---|---|---|
| NTSC | 236,250,000 / 11 | 12 | 4 | 341 | 262 | 60.0988 with rendering on |
| PAL | 53,203,425 / 2 | 16 | 5 | 341 | 312 | 50.0070 |

PAL keeps every dot, including on odd pictures. Blanking begins on line 241. The picture unit refreshes sprite
memory on lines 265 through 310 and prepares the next picture on line 311. It blanks the top row and two pixels on
each side, and exchanges the red and green emphasis bits. The PAL palette uses a color reference shifted by −15°.

The input `even = true` runs one picture per world tick. At 60 Hz it slows NTSC by about 0.16% and speeds PAL up
by about 20%. For one PAL picture per tick near the console's speed, use a world rate of 50 Hz.

## In a world of your own

[`Decks`](decks.puck) has all that it takes:

```puck
if let why = Decks.insert(&deck, cartridge, DeckMachines.PowerOn()) { return }
Decks.press(&deck, 0, .a | .right)                          // what the first player holds from now on
Decks.run_tick(&deck, cartridge, rate)                      // the world's ticks per second
let code = deck.picture[y * Decks.wide + x] & 511
let color = if deck.machine.picture.is_pal then DeckColors.pal_colors[code] else DeckColors.colors[code]
if not Decks.hear(&deck, &samples) { return }               // the interval overflowed
let save = Decks.kept(&deck)                                // the memory that the battery keeps
```

To choose the chip in your own world, pass `DeckMachines.PowerOn(mapper4 = DeckCartridges.Mapper4.mmc6)`
or use `DeckCartridges.Mapper4.alternate`. A choice that conflicts with the board or a named chip in the file
returns `Refusal.board`.

`DeckMachines.PowerOn(phase = 3, fill = 0xFF)` chooses the clock alignment (0 to 3 on NTSC, 0 to 4 on PAL) and the
byte in the processor's 2 KiB of work memory. Both default to zero. Reset leaves memory alone.
Use `DeckMachines.PowerOn(pal = true)` for PAL or `false` for NTSC. Without a choice, a file marked for both
regions or for the Dendy uses NTSC. For Famicom startup use
`DeckMachines.PowerOn(pal = false, independent_picture = true)`.

Give `Decks.run_tick` the rate of the world, a divisor of 50,400. The module takes it as an input alongside the world's
`rate` declaration. Each tick divides the master frequency by the world rate, carrying the exact remainder to the
next tick. At 60 Hz that gives 3,937,500/11 master ticks on NTSC and 53,203,425/120 on PAL.
`Decks.run_picture` goes to the next whole picture instead. `Decks.run` takes any number of clock ticks.

With `deck.tones.is_on = true`, call `Decks.hear` once each tick. At 60 Hz its 800 samples give exactly 48,000 a second.
Each call takes the processor cycles completed since the last one. A cycle still under way belongs to the next call,
and a change of level that rings into the next tick carries over too. At 120 Hz give it 400 samples. Where the rate
does not divide 48,000, choose a whole buffer size and the host resamples. Below 54 Hz on NTSC or 50 Hz on PAL,
run and hear in shorter pieces so the 33,253 places for changes cannot fill. If a change does
not fit, `hear` returns false and fills the buffer with silence. The next interval starts at the last known level.

A `Deck` holds no address. So `copy = deck` is a save of the whole machine at any tick, and as many decks as you like run
beside each other. It does the same on every system, down to the last bit, and there is no float in it. For many small
machines, take [`DeckMachines`](deckmachines.puck) with [`DeckRunners`](deckrunners.puck) and give each just the memory
that its cartridge asks for ([`DeckCartridges.memory_of`](deckcartridges.puck)).

For a seven-pin Vaus paddle, set `machine.pads[port].paddle` to the raw dial byte and use A for the button.
The controller reads return the dial on D4, most significant bit first, and the button on D3.
Set the dial to `none` for an ordinary pad. The bundled world uses ordinary pads.

What lasts and what does not: the calls of `Decks`, the numbers of `DeckColors` and the bytes of `Decks.kept` stay as they
are when boards, regions or channels are added. The fields within a machine are those of this build, as with any state.

## What it is made of

| | |
|---|---|
| [`DeckProcessors`](deckprocessors.puck) | the processor: all 256 opcodes, each cycle with its address, also those that nobody wrote down |
| [`DeckPictures`](deckpictures.puck) | the picture unit, dot by dot |
| [`DeckSounds`](decksounds.puck), [`DeckTones`](decktones.puck) | the five console channels, the three MMC5 channels and the samples made from them |
| [`DeckBoards`](deckboards.puck), [`DeckCartridges`](deckcartridges.puck) | iNES and NES 2.0 files for NROM, NROM-368, MMC1, UxROM, CNROM, MMC3 (including alternate MMC3 and MMC6), MMC5, AxROM, Color Dreams, VRC2a, Action 53 and BNROM |
| [`DeckMachines`](deckmachines.puck) | all of it together, tick by tick: who has the bus, and when who sees what |
| [`DeckClocks`](deckclocks.puck) | crystal frequencies and processor dividers |
| [`DeckRunners`](deckrunners.puck), [`DeckLines`](decklines.puck) | the same, fast |

`DeckMachines.step` is what the machine is. One reads there what happens in which tick, and everything that is known of the
real one goes there first. `DeckRunners.run` ends at the same state, bit for bit, many times sooner:

- The processor runs whole instructions ahead for as long as no interrupt, no byte for a sample and no register can come in
  between. How long that is follows from the other parts, which say when they next could call.
- The picture follows when somebody asks for it, by whole tiles and whole lines, eight dots in a word.
- The sound follows from one change of a tone to the next.
- A program that only waits, in a loop or for a flag of the picture, is not run round by round.
- Whatever does not fit goes cycle by cycle, by the code of the plain way.

[MMC5](https://www.nesdev.org/wiki/INES_Mapper_005) uses the tick-by-tick path throughout. The chip can
map writable memory over program code and counts scanlines from individual picture reads. It has program
and pattern banks, RAM protection, ExRAM, extended attributes, fill mode, the multiplier and scanline IRQs.

For a vertical split, `$5200` chooses the side and tile boundary, `$5201` sets the vertical origin for
the next picture and `$5202` selects a 4 KiB pattern bank. ExRAM modes 0 and 1 supply the names and
ordinary attribute quadrants on that side. The other side can still use extended attributes. The default
CL wiring takes fine vertical scroll from the picture unit. To give the split its own fine scroll, pass
`DeckMachines.PowerOn(split_fine = true)` for SL wiring.

[MMC5 audio](https://www.nesdev.org/wiki/MMC5_audio) adds two pulses without sweep and an 8-bit DAC.
The pulse envelopes and lengths use the divider of 7,424 processor cycles inferred from the chip layout.
The DAC starts at `$FF`. In read mode, program reads at `$8000` through `$BFFF` feed it. In write mode
use `$5011`. A zero holds the last output and can raise an interrupt. Read `$5010` to acknowledge the
PCM interrupt and `$5204` to acknowledge the scanline interrupt. The machine reports the MMC5A revision.
The mixer inverts the cartridge channels and halves the combined level for headroom. The PCM gain uses
the console sample channel's full range as its reference for 127 steps.

Mapper 34 selects BNROM only. NINA-001 boards are refused when the submapper or pattern ROM size identifies them.

No shortcut knows a game, and none is right only most of the time. [The trials](../../../../tests/decktrials/README.md) hold the
two against each other, with cartridges that they make by chance and with real ones.

## How right it is

The native trials compare the processor with the single-step vectors and the nestest log. AccuracyCoin and the
30 NTSC cartridges of blargg run at all four clock alignments. The ten PAL tests run at all five. Each runs
both tick by tick and with acceleration.

| | |
|---|---|
| [AccuracyCoin](https://github.com/100thCoin/AccuracyCoin) | 144 of 144 |
| [the vectors for one step of a 6502](https://github.com/SingleStepTests/65x02), `nes6502` | 2,560,000 of 2,560,000, each cycle |
| `nestest` against its log | all 8,991 lines |
| `cpu_interrupts_v2`, `ppu_vbl_nmi`, `apu_test`, `mmc3_test_2` and `mmc3_test/6-MMC6` of blargg | 30 of 30 |
| `pal_apu_tests` of blargg on PAL | 10 of 10 |

NTSC uses the RP2A03G and RP2C02G, PAL the RP2A07 and RP2C07. Where a real chip does something
that hangs on its warmth or on the one that somebody has, such as the constant in two opcodes, one value is taken.

[The collection](https://github.com/christopherpow/nes-test-roms) that includes nestest and blargg's tests has 290 cartridges.
At phase zero, 184 report success, 114 at `$6000` and 70 by [other results](../../../../tests/decktrials/README.md)
on screen or in processor memory. Four files fail, none are refused and 102 have no recognized verdict.
This run selects MMC6 for `6-MMC6`, alternate MMC3 for `6-MMC3_alt` and `5.MMC3_rev_A`, and PAL for
`pal_apu_tests`. A refusal or a missing verdict fails the command, including measurements without a pass threshold.

- `NEStress` scores 48/48 on the CPU and 12/14 on the PPU. `test28` reports bus conflict code 2 before its menu.
  Both copies of `scanline` show two star pixels in the first band once every four pictures. The
  [reference comparisons](../../../../tests/decktrials/README.md#reference-comparisons) check all four
  original files against ares v148. Both emulators show these failures. The separate
  [corrected diagnostics](../../../../tests/decktrials/README.md#corrected-diagnostics) use in-memory
  copies and do not contribute to the collection totals.
- The [interactive checks](../../../../tests/decktrials/README.md#interactive-programs-and-rendered-results)
  match on 16 files, including the separate controller page of `NEStress` and the scrolling demo with
  Famicom startup. Each checks a specific behavior.
- The separate `boards` and `boards-plain` commands check the startup of 15 cartridges. They cover
  BNROM, Color Dreams, VRC2a, Action 53, MMC5, NROM-368, small AxROM pattern RAM and the damaged NROM header.
  Both commands match all 15 recorded states after 120 frame intervals.
- The ten `pal_apu_tests` print a result and store it at `$F8`. Both commands that read these results check
  both outputs. The separate `pal-apu` command also requires all ten distinct titles.

[Holy Mapperel](https://github.com/pinobatch/holy-mapperel) (zlib) finds out on which board it is, and tries all of its
banks and its memory. Of 320 cartridges made of it for NROM, MMC1, UxROM, CNROM, MMC3 and AxROM, 307 get a clean sheet. The other
13 ask for what such a board does not do: that 2 or 4 KiB of memory hold 8, or that one with 16 or 32 KiB chooses its banks
as others do. [The sound tests of bbbradsmith](https://github.com/bbbradsmith/nes-audio-tests) play the channels at all
their levels beside each other. Each pulse and triangle comes out within 0.02% of the loudest from what the
[published formula](https://www.nesdev.org/wiki/APU_Mixer) says.

What differs between consoles is as blargg's was, whose tests ask for it: the colors when the power comes on, and the bits
that `ANE` and `LXA` find high. The vectors want another number there and get it.

## What more it could take

- **A board:** a kind in `DeckCartridges.Board`, its sizes in `fits`, and its reads and writes in `DeckBoards`. The fast way
  asks a board four things: which memory lies at an address (`program_windows` and `pattern_windows`), whether it watches
  the lines of the picture (`watches`), whether a write to it can be seen (`shows`), and whether plain memory lies at an
  address (`plain_ram`). A board that says yes too often is slower and never wrong.
- **Dendy:** the processor divider and the start of blanking differ from the PAL console.

## Origin

Written for this engine from what [nesdev.org](https://www.nesdev.org/wiki/) and the tests above say of the hardware. No code
of another emulator is in it. The older Puck had one in C#, of which the way to work out the colors came along.
