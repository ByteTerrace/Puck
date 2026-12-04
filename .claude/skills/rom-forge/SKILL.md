---
name: rom-forge
description: "Authors and compiles native Puck cartridges and boot firmware. Covers cartridge .puck, forge.open, forge.play, target compilers, and measured cartridge cost. Emulator core: gaming-bricks."
---

# Cartridge authoring

| Task | Owner |
|---|---|
| Define or lower a cartridge | `CartridgeDocuments`, `CartridgeRuleLowering` and `CartridgeStateLayout` in Forge. The vocabulary lives in `Puck.GamingBricks.Transpiler`. |
| Emit a target image | `HgbCartridgeCompiler`, `AgbCartridgeCompiler` or `DeckCartridgeCompiler` in the target's Forge project. Keep control-flow lowering shared. |
| Prepare in-world content | `CartridgeContentProvider`, `ForgeCommandModule` and the machine's authored `contentFolders`. |
| Measure a new operation | `CartridgeCostMeasurement` supplies the probes and `CartridgeCostProfile` supplies per-target weights. |

Compile to a disposable output with `puck compile <source>.puck --output <path>.cartridge.json --validate`. In the World, `forge.open <path>.cartridge.json` opens the JSON draft. `forge.play <screen> <output>.cartridge.json` writes the draft into a declared machine content folder and inserts it. Use a machine's configured source path when it has no such folder. Get the exact grammar with `help forge`.

Cost is advice. Capacity is enforced by the target compiler. Run `puck cartridge-cost` to measure new weights on the target hardware model.

SM83 verification reads need to wait for OAM DMA to finish. Use `VerifyMachineDriver` and wait for the observable state before inspecting WRAM.

## Boot ROMs

`BootRomBuilder` and `AgbFirmwareCompiler` derive firmware through the shared cache. Use `puck firmware hgb --output <dir>` or `puck firmware agb --output <dir>` for an export. [AGB firmware](../../../src/Puck.AdvancedGamingBrick/Firmware/README.md)

## Route adjacent work

| Skill | For |
|---|---|
| [gaming-bricks](../gaming-bricks/SKILL.md) | Core behavior, traces, clocks and snapshots. |
| [puck-dsl](../puck-dsl/SKILL.md) | Syntax and diagnostics. |
| [puck-world](../puck-world/SKILL.md) | Hosted machines and live verification. |
