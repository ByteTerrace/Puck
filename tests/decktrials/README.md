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

Seeds below 2^32 stand for NROM, MMC1 and MMC3. From 1, 2 and 3 times 2^32 on come UxROM, CNROM and AxROM.

The interpreter gives these up for their length. Machine code and WebAssembly run them to the end.

## With files

No cartridge of anybody is in the checkout. The program takes them by path:

    puckc link tests/decktrials src/std/emulators/humblegamingdeck --platform linux --out-file out/decktrials
    out/decktrials coin 0 AccuracyCoin.nes

| Command | What it does | With |
|---|---|---|
| `steps <file>...` | takes each step and compares registers, memory and every cycle on the bus | the files in `nes6502/v1` of [SingleStepTests](https://github.com/SingleStepTests/65x02) (MIT) |
| `log <nestest.nes> <nestest.log>` | compares each line | `nestest` |
| `verdicts <phase> <cartridge>...` | runs until the cartridge says how it went at `$6000` | those of blargg |
| `coin <phase> <AccuracyCoin.nes>` | runs all of its tests and names what fails | [AccuracyCoin](https://github.com/100thCoin/AccuracyCoin) (MIT) |
| `verdicts-plain`, `coin-plain` | the same, tick by tick | |
| `lockstep <seed> <pictures> <cartridge>...` | runs both ways beside each other with buttons by chance, or with only Start for the seed 0 | any |
| `wild <first seed> <count> <pictures>` | the same with cartridges by chance | nothing |
| `speed <pictures> <cartridge>...`, `speed-heard` | pictures a second on one core, without and with the samples | any |
| `hear <ticks> <cartridge>` | writes 800 samples of 16 bits for each sixtieth of a second, 48,000 in a second | any |

The phase, from 0 to 3, is how the clocks of the chips lie to each other when the power comes on. A change of the machine
has to pass `verdicts` and `coin` with all four. Where `lockstep` or `wild` finds a difference, it looks for the shortest
piece that has it, and tells the instructions in front of it.

`nestest` and the cartridges of blargg are in [a collection of such tests](https://github.com/christopherpow/nes-test-roms)
that does not say under which license.
