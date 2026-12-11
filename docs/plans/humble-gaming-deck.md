# Humble Gaming Deck

State-of-the-art deterministic NES/Famicom core (`Puck.HumbleGamingDeck`, prefix `Hgd`) targeting every applicable AccuracyCoin verdict, SingleStepTests `nes6502` bus-cycle vector, blargg/board suites, and divergence-free co-simulation against a pinned Mesen build. Settled choices live in [machines decisions](../decisions/machines-and-cartridges.md#the-humble-gaming-deck); the core sits under [the Deck manual](../emulation/hgd/README.md).

## Packages

1. **NTSC accuracy.** Close remaining AccuracyCoin verdicts and blargg suites: DMA get/put parity, DMC load/reload/abort and halted-read partial address decoding, PPU sub-dot register timing (`$2002` races, `$2006` delay, OAMADDR corruption), per-bit open-bus decay, and master-timestamped Mesen co-simulation trace.
2. **Common boards.** Add UxROM, CNROM, AxROM, MMC6, bus conflicts, public board suites, MMC3-revision IRQ traces and co-simulation beside NROM/MMC1/MMC3, and a fixture for MMC1's large-ROM PRG remap, which has none.
3. **Regional hardware.** Add PAL (2C07, 16/5 divider) and Dendy (15/5) `HgdConsoleModel` variants and all CPU/PPU alignment phases; verify against regional corpora.
4. **Long-tail boards.** Implement committed iNES mappers — MMC2/4 (9, 10), MMC5 (5), Konami VRC2/4/6/7 (21, 22, 23, 24, 25, 26, 85), Sunsoft FME-7 (69), Namco 163 (19), Namco 108 (206), Bandai FCG/LZ93D50 (16, 159), discrete (11, 66, 34, 71), homebrew (28, 31) — and refuse all others by name. Each board requires NESdev register fixture laws, public test ROM pass (Holy Mapperel / board tests), mid-IRQ snapshot/fork replay, and Mesen co-simulation; generate the evidence matrix from `Puck.HumbleGamingDeck.Post`.
5. **Expansion audio.** Implement VRC6, VRC7, MMC5, Namco 163 and Sunsoft 5B timestamped integer generators plus presentation gains.
6. **Famicom Disk System.** Implement RAM adapter, drive timing/IRQ, writable disk overlays, and FDS audio against user-supplied BIOS (local by-hand verification only; never committed).
7. **Peripherals.** Implement Four Score, Zapper (light sense computed from core pixel history at beam position, never presented image), Famicom microphone, and selected paddles/mats/keyboards.
8. **World cabinets.** Complete ordered provider operations while recording (including cartridge swaps) and consume the boot-anchored replay receipt from [machines and cartridges](machines-and-cartridges.md#the-cabinet-module).

## Open items

- **Emulation rate.** `HgdMachine.RunCycles` runs whole CPU cycles with the PPU caught up lazily, the board's M2 edges and the APU's quiet cycles as closed forms (see [CPU and timing](../emulation/hgd/cpu-and-timing.md#clock-edges-and-the-cpu)). The CPU's microsequencer is now the largest per-cycle cost: `NextAccess` and `Advance` re-decode the address mode and step on every cycle. Remaining cuts (each preserving `QuietTickEquivalenceLawTests` and battery results):
  1. Drive the CPU from a per-opcode, per-step access table, so a cycle is one table lookup and one transaction rather than two mode switches.
  2. Move nine-bit palette conversion (`HgdPalette.Convert` + `RepackFramebuffer`) onto a GPU palette pass (widening `Indexed8` to a 512-entry index format) to cut ~1.2 MB/frame of CPU repacking.
- **`DeckCartridgeEmitter` gaps.** Support MMC3 scanline-IRQ raster rows and sprite-zero status panels; add banked code trampolines past the fixed 16 KiB `$C000` bank and per-stream audio banks; reduce `CartridgeCostProfile.Deck.MapWrite` attribute-update cost.

---

[Machines and cartridges](machines-and-cartridges.md) · [Plans](README.md)
