# Cartridge authoring (Forge) and boot firmware

## Current owners

- **Lowering & vocabulary:** `CartridgeDocuments`, `CartridgeRuleLowering`, and `CartridgeStateLayout` in `Puck.GamingBricks.Forge`; language vocabulary in `Puck.GamingBricks.Transpiler`.
- **Target compilers:** `HgbCartridgeCompiler`, `AgbCartridgeCompiler`, and `DeckCartridgeCompiler` in their respective Forge projects (keep control-flow lowering shared).
- **In-world workflow:** `CartridgeContentProvider`, `ForgeCommandModule`, and a machine's authored `contentFolders`.
- **Cost probes:** `CartridgeCostMeasurement` and `CartridgeCostProfile` supply per-target weights; cost is advisory while capacity is enforced by the target compiler (`puck bench calibrate cartridges`).

## Compile and test commands

```text
puck compile <source>.puck --output <path>.cartridge.json --validate
puck bench calibrate cartridges
puck firmware hgb --output <dir>
puck firmware agb --output <dir>
```

- In a running World: `forge.open <path>.cartridge.json` loads a draft and `forge.play <screen> <output>.cartridge.json` writes it into the machine's content folder and inserts it (`help forge` prints exact syntax).
- **SM83 WRAM hazard:** Verification reads must wait for OAM DMA completion—use `VerifyMachineDriver` and wait for observable state before inspecting WRAM.
- **Boot ROMs:** `BootRomBuilder` and `AgbFirmwareCompiler` derive images into the shared cache (AGB firmware requires LLVM 19.1.6 `clang` + `ld.lld`; see [`src/Puck.AdvancedGamingBrick/Firmware/README.md`](../../../../src/Puck.AdvancedGamingBrick/Firmware/README.md)).
